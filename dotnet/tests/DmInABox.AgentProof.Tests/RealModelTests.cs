using DmInABox.AgentProof;
using Npgsql;
using OllamaSharp;

namespace DmInABox.AgentProof.Tests;

public class RealModelTests
{
    [Theory]
    [Trait("Category", "RealModel")]
    [InlineData("rollDice", "Call rollDice exactly once with formula 1d20 and reason attack, then report its result.")]
    [InlineData("searchRules", "Call searchRules exactly once with query attack, then report its result.")]
    public async Task OllamaToolCallsAreInterceptedAndReplayed(string expectedTool, string prompt)
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("Real-model tests must run only in CI.");
        await using var database = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."));
        var campaign = Guid.NewGuid();
        var action = Guid.NewGuid();
        await using (var setup = database.CreateCommand("""
            INSERT INTO campaign (id, name) VALUES (@campaign, 'Real model proof')
            ON CONFLICT (campaign_slot) DO NOTHING;
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, status)
            SELECT @action, id, @sequence, @key, 'PLAYER', 'test', 'PROCESSING'
            FROM campaign WHERE campaign_slot = 1;
            """))
        {
            setup.Parameters.AddWithValue("campaign", campaign);
            setup.Parameters.AddWithValue("action", action);
            setup.Parameters.AddWithValue("sequence", expectedTool == "rollDice" ? 1L : 2L);
            setup.Parameters.AddWithValue("key", action.ToString());
            await setup.ExecuteNonQueryAsync();
        }
        using var client = new OllamaApiClient("http://localhost:11434", "gemma4:e2b");
        var journal = new PostgresJournal(database);
        var tools = new ObservedTools(journal, action);
        var loop = new DurableToolLoop(journal, new AgentDecisions(client, prompt), tools);
        var answer = await loop.RunAsync(action);
        Assert.False(string.IsNullOrWhiteSpace(answer));
        Assert.Contains(expectedTool, tools.Names);
        var calls = tools.Names.Count;
        var replay = new DurableToolLoop(journal, new NoModelCalls(), tools);
        Assert.Equal(answer, await replay.RunAsync(action));
        Assert.Equal(calls, tools.Names.Count);
    }

    private sealed class ObservedTools(PostgresJournal journal, Guid action) : IRestrictedTools
    {
        private readonly CampaignTools tools = new(Path.Combine(AppContext.BaseDirectory, "srd"));
        public List<string> Names { get; } = [];
        public async Task<string> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
        {
            Assert.NotNull(await journal.FindStepAsync(action, 0, cancellationToken));
            Names.Add(call.Name);
            return await tools.ExecuteAsync(call, cancellationToken);
        }
    }

    private sealed class NoModelCalls : IModelDecisions
    {
        public Task<ModelStep> DecideAsync(IReadOnlyList<CompletedRound> history, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A completed action must replay its recorded model decisions.");
    }
}
