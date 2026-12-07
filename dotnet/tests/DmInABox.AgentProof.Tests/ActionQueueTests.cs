using DmInABox.Foundation;
using Npgsql;

namespace DmInABox.AgentProof.Tests;

public class ActionQueueTests
{
    [Theory]
    [InlineData("", "action")]
    [InlineData("key", " ")]
    public async Task RejectsInvalidSubmissionBeforeConnecting(string key, string text)
    {
        await using var database = NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused");
        await Assert.ThrowsAsync<ArgumentException>(() => new ActionQueue(database).SubmitPlayerActionAsync(key, text));
    }

    [Fact]
    public async Task RejectsInvalidCampaignSetupBeforeConnecting()
    {
        await using var database = NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused");
        var store = new CampaignStore(database);
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync("Campaign", " ", "Human", "Fighter", 10));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync("Campaign", "Hero", "Human", "Fighter", 0));
    }

    [Fact]
    public void ValidatesCorrectionsAgainstCharacterAndNormalisesInventory()
    {
        var state = new GameState(3, 10, [], new Dictionary<string, string>(), "NOT_STARTED");
        Assert.Equal("5", ActionQueue.CorrectionValue("hitPoints", "5", state));
        Assert.Equal("[\"Rope\",\"Torch\"]", ActionQueue.CorrectionValue("inventory", " Rope, , Torch ", state));
        Assert.Throws<ArgumentException>(() => ActionQueue.CorrectionValue("hitPoints", "11", state));
        Assert.Throws<ArgumentException>(() => ActionQueue.CorrectionValue("encounterState", "INVALID", state));
    }

    [Fact]
    [Trait("Category", "Migration")]
    public async Task DuplicateClaimsFailuresRetryAndRecoveryPreserveOrder()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("PostgreSQL integration tests must run only in CI.");
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."))
        {
            Database = "proof_queue"
        };
        await using var database = NpgsqlDataSource.Create(settings.ConnectionString);
        await new SchemaMigrator(database).MigrateAsync();
        var store = new CampaignStore(database);
        Assert.Null(await store.ReadAsync());
        await store.CreateAsync("Campaign", "Hero", "Human", "Fighter", 10);
        var initial = await store.ReadAsync();
        Assert.NotNull(initial);
        Assert.Equal("Hero", initial.Character.Name);
        Assert.Single(initial.Posts);
        var queue = new ActionQueue(database);
        var first = await queue.SubmitPlayerActionAsync("first", "First action");
        Assert.Equal(first, await queue.SubmitPlayerActionAsync("first", "Different text"));
        var second = await queue.SubmitPlayerActionAsync("second", "Second action");
        Assert.Equal(first, (await queue.ClaimNextAsync())!.Id);
        Assert.Null(await queue.ClaimNextAsync());
        await queue.FailAsync(first, "Failure");
        Assert.Null(await queue.ClaimNextAsync());
        await queue.RetryAsync(first);
        Assert.Equal(first, (await queue.ClaimNextAsync())!.Id);
        await queue.RecoverInterruptedAsync();
        Assert.Equal(first, (await queue.ClaimNextAsync())!.Id);
        await using (var mismatch = database.CreateCommand("UPDATE campaign_post SET status = 'FAILED' WHERE action_id = @id"))
        {
            mismatch.Parameters.AddWithValue("id", first);
            await mismatch.ExecuteNonQueryAsync();
        }
        var effects = new[] { new GameEffect("damage", 3, null, null, null) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.CompletePlayerActionAsync(first, "Narrative", effects));
        await using (var checkRollback = database.CreateCommand("""
            SELECT s.hit_points, a.status,
                (SELECT count(*) FROM action_journal j WHERE j.action_id = a.id)
            FROM campaign_action a JOIN character_sheet s ON s.campaign_id = a.campaign_id WHERE a.id = @id
            """))
        {
            checkRollback.Parameters.AddWithValue("id", first);
            await using var reader = await checkRollback.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(10, reader.GetInt32(0));
            Assert.Equal("PROCESSING", reader.GetString(1));
            Assert.Equal(0L, reader.GetInt64(2));
        }
        await using (var repair = database.CreateCommand("UPDATE campaign_post SET status = 'PROCESSING' WHERE action_id = @id"))
        {
            repair.Parameters.AddWithValue("id", first);
            await repair.ExecuteNonQueryAsync();
        }
        await queue.CompletePlayerActionAsync(first, "Narrative", effects);
        await using (var completed = database.CreateCommand("""
            SELECT s.hit_points, p.response, j.tool_type FROM campaign_action a
            JOIN character_sheet s ON s.campaign_id = a.campaign_id
            JOIN campaign_post p ON p.action_id = a.id
            JOIN action_journal j ON j.action_id = a.id AND j.tool_key = 'campaign-update'
            WHERE a.id = @id
            """))
        {
            completed.Parameters.AddWithValue("id", first);
            await using var reader = await completed.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(7, reader.GetInt32(0));
            Assert.Equal("Narrative", reader.GetString(1));
            Assert.Equal("CAMPAIGN_UPDATE", reader.GetString(2));
        }
        Assert.Equal(second, (await queue.ClaimNextAsync())!.Id);
        await queue.CompletePlayerActionAsync(second, "Next", []);
        var correction = await queue.SubmitCorrectionAsync("correction", "hitPoints", "5", "Mistake");
        Assert.Equal(correction, await queue.SubmitCorrectionAsync("correction", "hitPoints", "5", "Mistake"));
        Assert.Equal(correction, (await queue.ClaimNextAsync())!.Id);
        await queue.CompleteCorrectionAsync(correction);
        var snapshot = await store.ReadAsync();
        Assert.NotNull(snapshot);
        Assert.Equal(initial.Id, snapshot.Id);
        Assert.Equal(5, snapshot.Character.HitPoints);
        Assert.Equal(4, snapshot.Posts.Count);
        Assert.Single(snapshot.Corrections);
        Assert.Contains(snapshot.Posts, post => post.ActionId == first &&
            post.Tools.Any(tool => tool.ToolType == "CAMPAIGN_UPDATE"));
        await using (var audit = database.CreateCommand("""
            SELECT s.hit_points, c.old_value, c.new_value, j.tool_type, p.status
            FROM character_correction c JOIN character_sheet s ON s.campaign_id = c.campaign_id
            JOIN action_journal j ON j.action_id = c.action_id AND j.tool_key = 'campaign-update'
            JOIN campaign_post p ON p.action_id = c.action_id WHERE c.action_id = @id
            """))
        {
            audit.Parameters.AddWithValue("id", correction);
            await using var auditReader = await audit.ExecuteReaderAsync();
            Assert.True(await auditReader.ReadAsync());
            Assert.Equal(5, auditReader.GetInt32(0));
            Assert.Equal("7", auditReader.GetString(1));
            Assert.Equal("5", auditReader.GetString(2));
            Assert.Equal("PLAYER_CORRECTION", auditReader.GetString(3));
            Assert.Equal("COMPLETED", auditReader.GetString(4));
        }
        await using var counts = database.CreateCommand("""
            SELECT count(*), count(*) FILTER (WHERE idempotency_key = 'first')
            FROM campaign_action
            """);
        await using var countReader = await counts.ExecuteReaderAsync();
        Assert.True(await countReader.ReadAsync());
        Assert.Equal(4L, countReader.GetInt64(0));
        Assert.Equal(1L, countReader.GetInt64(1));
    }
}
