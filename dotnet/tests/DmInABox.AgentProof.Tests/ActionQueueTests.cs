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
        await using (var setup = database.CreateCommand("""
            INSERT INTO campaign (id, name) VALUES (@id, 'Campaign');
            INSERT INTO character_sheet (campaign_id, name, species, class_name, level, hit_points, max_hit_points, inventory)
            VALUES (@id, 'Hero', 'Human', 'Fighter', 1, 10, 10, '[]');
            """))
        {
            setup.Parameters.AddWithValue("id", Guid.NewGuid());
            await setup.ExecuteNonQueryAsync();
        }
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
        await using var counts = database.CreateCommand("""
            SELECT count(*), count(*) FILTER (WHERE idempotency_key = 'first')
            FROM campaign_action
            """);
        await using var countReader = await counts.ExecuteReaderAsync();
        Assert.True(await countReader.ReadAsync());
        Assert.Equal(2L, countReader.GetInt64(0));
        Assert.Equal(1L, countReader.GetInt64(1));
    }
}
