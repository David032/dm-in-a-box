using DmInABox.AgentProof;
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
        using var client = new OllamaApiClient("http://localhost:11434", "gemma4:e2b");
        var journal = new DurableToolLoopTests.MemoryJournal();
        var tools = new FixtureTools(journal);
        var loop = new DurableToolLoop(journal, new AgentDecisions(client, prompt), tools);
        var action = Guid.NewGuid();
        var answer = await loop.RunAsync(action);
        Assert.False(string.IsNullOrWhiteSpace(answer));
        Assert.Contains(expectedTool, tools.Names);
        var calls = tools.Names.Count;
        Assert.Equal(answer, await loop.RunAsync(action));
        Assert.Equal(calls, tools.Names.Count);
    }

    private sealed class FixtureTools(DurableToolLoopTests.MemoryJournal journal) : IRestrictedTools
    {
        public List<string> Names { get; } = [];
        public Task<string> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
        {
            Assert.NotEmpty(journal.Steps);
            Names.Add(call.Name);
            return Task.FromResult(call.Name == "rollDice" ? """{"total":12}""" : """{"excerpt":"Make an attack roll."}""");
        }
    }
}
