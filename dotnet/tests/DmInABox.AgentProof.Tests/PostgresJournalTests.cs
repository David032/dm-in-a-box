using DmInABox.AgentProof;
using Npgsql;

namespace DmInABox.AgentProof.Tests;

public class PostgresJournalTests
{
    [Fact]
    [Trait("Category", "Postgres")]
    public async Task JournalReadsJavaDecisionsAndKeepsFirstCommittedValues()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("PostgreSQL integration tests must run only in CI.");
        await using var database = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."));
        var campaign = Guid.NewGuid();
        var action = Guid.NewGuid();
        await using (var setup = database.CreateCommand("""
            INSERT INTO campaign (id, name) VALUES (@campaign, 'Proof');
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, status)
            VALUES (@action, @campaign, 1, 'proof', 'PLAYER', 'test', 'PROCESSING');
            INSERT INTO action_model_step (action_id, step, response)
            VALUES (@action, 0, '{"text":null,"calls":[{"id":"abc","type":"function","name":"rollDice","arguments":"{\"formula\":\"1d20\",\"reason\":\"attack\"}"}]}');
            """))
        {
            setup.Parameters.AddWithValue("campaign", campaign);
            setup.Parameters.AddWithValue("action", action);
            await setup.ExecuteNonQueryAsync();
        }
        var journal = new PostgresJournal(database);
        var step = await journal.FindStepAsync(action, 0, default);
        Assert.Equal("rollDice", Assert.Single(step!.Calls).Name);
        var winningStep = await journal.RecordStepAsync(action, 0, new ModelStep("different", []), default);
        Assert.Equal("abc", Assert.Single(winningStep.Calls).Id);
        Assert.Equal("first", await journal.RecordResultAsync(action, "tool:0:0", "DICE_ROLL", "{}", "first", default));
        Assert.Equal("first", await journal.RecordResultAsync(action, "tool:0:0", "DICE_ROLL", "{}", "second", default));
        Assert.Equal("first", await journal.FindResultAsync(action, "tool:0:0", default));
        await journal.EnsureReplaySafeAsync(action, default);
        var legacy = Guid.NewGuid();
        await using (var setupLegacy = database.CreateCommand("""
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, status)
            VALUES (@action, @campaign, 2, 'legacy', 'PLAYER', 'test', 'PROCESSING');
            INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
            VALUES (@action, 'roll:0', 'DICE_ROLL', '{}', '{}');
            """))
        {
            setupLegacy.Parameters.AddWithValue("action", legacy);
            setupLegacy.Parameters.AddWithValue("campaign", campaign);
            await setupLegacy.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<IncompatibleReplayException>(() => journal.EnsureReplaySafeAsync(legacy, default));
    }
}
