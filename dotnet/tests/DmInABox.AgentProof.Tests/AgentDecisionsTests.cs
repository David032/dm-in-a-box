using System.Runtime.CompilerServices;
using DmInABox.AgentProof;
using Microsoft.Extensions.AI;

namespace DmInABox.AgentProof.Tests;

public class AgentDecisionsTests
{
    [Fact]
    public async Task AgentReturnsFunctionCallsWithoutInvokingThem()
    {
        using var client = new FakeClient();
        var source = new AgentDecisions(client, "Use a tool.");
        var decision = await source.DecideAsync([], CancellationToken.None);
        Assert.Equal("rollDice", Assert.Single(decision.Calls).Name);
        Assert.Equal(1, client.Requests);
        Assert.Equal(2, client.ToolCount);
    }

    [Fact]
    public async Task AgentReceivesRecordedToolResultsInHistory()
    {
        using var client = new FakeClient();
        var source = new AgentDecisions(client, "Use a tool.");
        var call = new ToolCall("call-1", "function", "rollDice", """{"formula":"1d20","reason":"attack"}""");
        await source.DecideAsync([new CompletedRound(new ModelStep(null, [call]), ["recorded"])], CancellationToken.None);
        var result = Assert.Single(client.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>());
        Assert.Equal("call-1", result.CallId);
        Assert.Equal("recorded", result.Result);
    }

    private sealed class FakeClient : IChatClient
    {
        public int Requests { get; private set; }
        public int ToolCount { get; private set; }
        public List<ChatMessage> Messages { get; private set; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Requests++;
            ToolCount = options?.Tools?.Count ?? 0;
            Messages = messages.ToList();
            var call = new FunctionCallContent("call-1", "rollDice",
                new Dictionary<string, object?> { ["formula"] = "1d20", ["reason"] = "attack" });
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])));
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
