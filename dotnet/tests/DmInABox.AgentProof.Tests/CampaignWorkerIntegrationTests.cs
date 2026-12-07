using System.Runtime.CompilerServices;
using System.Net;
using DmInABox.AgentProof;
using DmInABox.Foundation;
using DmInABox.Web;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace DmInABox.AgentProof.Tests;

public class CampaignWorkerIntegrationTests
{
    [Fact]
    [Trait("Category", "Migration")]
    public async Task LegacyRollFailsWithRecoveryGuidanceWithoutCallingModel()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("PostgreSQL integration tests must run only in CI.");
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."))
        {
            Database = "proof_legacy"
        };
        await using var database = NpgsqlDataSource.Create(settings.ConnectionString);
        await new SchemaMigrator(database).MigrateAsync();
        var store = new CampaignStore(database);
        await store.CreateAsync("Campaign", "Hero", "Human", "Fighter", 10);
        var queue = new ActionQueue(database);
        var action = await queue.SubmitPlayerActionAsync("legacy", "I attack.");
        await using (var command = database.CreateCommand("""
            INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
            VALUES (@action, 'roll:0', 'DICE_ROLL', '1d20', '{"total":17}')
            """))
        {
            command.Parameters.AddWithValue("action", action);
            await command.ExecuteNonQueryAsync();
        }
        using var client = new SimpleClient();
        var dm = new DmInABox.DungeonMaster.DungeonMaster(database, client,
            new CampaignTools(Path.Combine(AppContext.BaseDirectory, "srd")));
        using var worker = new CampaignWorker(queue, dm, NullLogger<CampaignWorker>.Instance, TimeSpan.FromMilliseconds(20));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (true)
            {
                var view = await store.ReadAsync(timeout.Token);
                var post = Assert.Single(view!.Posts, post => post.ActionId == action);
                if (post.Status == "FAILED")
                {
                    Assert.Contains("backup", post.FailureMessage);
                    Assert.Contains("Java", post.FailureMessage);
                    Assert.Equal(0, client.Calls);
                    break;
                }
                await Task.Delay(50, timeout.Token);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "Migration")]
    public async Task ProcessesAnActionAndCorrectionSequentially()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("PostgreSQL integration tests must run only in CI.");
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."))
        {
            Database = "proof_worker"
        };
        await using var database = NpgsqlDataSource.Create(settings.ConnectionString);
        await new SchemaMigrator(database).MigrateAsync();
        var store = new CampaignStore(database);
        await store.CreateAsync("Campaign", "Hero", "Human", "Fighter", 10);
        var queue = new ActionQueue(database);
        await queue.SubmitPlayerActionAsync("action", "I wait.");
        await queue.SubmitCorrectionAsync("correction", "hitPoints", "5", "Mistake");
        using var client = new SimpleClient(failFirst: true);
        using var retry = new RetryChatClient(client);
        var dm = new DmInABox.DungeonMaster.DungeonMaster(database, retry,
            new CampaignTools(Path.Combine(AppContext.BaseDirectory, "srd")));
        using var worker = new CampaignWorker(queue, dm, NullLogger<CampaignWorker>.Instance, TimeSpan.FromMilliseconds(20));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (true)
            {
                var view = await store.ReadAsync(timeout.Token);
                if (view is not null && view.Posts.Count == 3 && view.Posts.All(post => post.Status == "COMPLETED"))
                {
                    Assert.Equal(5, view.Character.HitPoints);
                    Assert.Single(view.Corrections);
                    Assert.Equal(3, client.Calls);
                    break;
                }
                await Task.Delay(50, timeout.Token);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class SimpleClient(bool failFirst = false) : IChatClient
    {
        public int Calls { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (failFirst && Calls == 1)
                throw new HttpRequestException("Temporary model failure.", null, HttpStatusCode.ServiceUnavailable);
            var text = Calls == (failFirst ? 2 : 1) ? "The player waits." : """{"response":"You wait.","effects":[]}""";
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            throw new NotSupportedException();
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
