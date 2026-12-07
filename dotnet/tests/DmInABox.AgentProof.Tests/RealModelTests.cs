using DmInABox.AgentProof;
using DmInABox.Foundation;
using DmInABox.Web;
using Microsoft.Extensions.AI;
using Npgsql;
using OllamaSharp;
using DungeonMasterService = DmInABox.DungeonMaster.DungeonMaster;

namespace DmInABox.AgentProof.Tests;

public class RealModelTests
{
    [Fact]
    [Trait("Category", "RealModel")]
    public async Task MissingOllamaModelProducesActionableFailure()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("Real-model tests must run only in CI.");
        using IChatClient client = new OllamaApiClient("http://localhost:11434", "dm-in-a-box-model-that-does-not-exist");
        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")]));
        var message = CampaignWorker.FailureMessage(exception);
        Assert.Contains("model may not be available in Ollama", message);
        Assert.Contains("ollama pull", message);
    }

    [Fact]
    [Trait("Category", "RealModel")]
    public async Task RealModelResolvesAndPublishesCampaignAction()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("Real-model tests must run only in CI.");
        await using var database = NpgsqlDataSource.Create(
            Environment.GetEnvironmentVariable("PROOF_GAMEPLAY_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_GAMEPLAY_POSTGRES."));
        await new SchemaMigrator(database).MigrateAsync();
        var campaigns = new CampaignStore(database);
        await campaigns.CreateAsync("Real model campaign", "Hero", "Human", "Fighter", 10);
        var queue = new ActionQueue(database);
        var id = await queue.SubmitPlayerActionAsync("real-gameplay", "I look around the room carefully.");
        var action = await queue.ClaimNextAsync();
        Assert.NotNull(action);
        Assert.Equal(id, action.Id);
        using var client = new OllamaApiClient("http://localhost:11434", "gemma4:e2b");
        var dm = new DungeonMasterService(database, client, new CampaignTools(Path.Combine(AppContext.BaseDirectory, "srd")));
        var resolution = await dm.ResolveAsync(action);
        Assert.False(string.IsNullOrWhiteSpace(resolution.Response));
        await queue.CompletePlayerActionAsync(id, resolution.Response, resolution.Effects);
        var campaign = await campaigns.ReadAsync();
        var post = Assert.Single(campaign!.Posts, post => post.ActionId == id);
        Assert.Equal("COMPLETED", post.Status);
        Assert.Equal(resolution.Response, post.Response);
        Assert.Contains(post.Tools, tool => tool.ToolKey == "srd-search");
        Assert.NotNull(await new PostgresJournal(database).FindStepAsync(id, 0, default));
    }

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
