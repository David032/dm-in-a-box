using DmInABox.AgentProof;

namespace DmInABox.AgentProof.Tests;

public class DurableToolLoopTests
{
    private static readonly ToolCall Roll = new("one", "function", "rollDice", """{"formula":"1d20+2","reason":"attack"}""");
    private static readonly ToolCall Search = new("two", "function", "searchRules", """{"query":"attack"}""");

    [Fact]
    public async Task RetryReplaysDecisionsAndRecordedOutcomes()
    {
        var journal = new MemoryJournal();
        var model = new SequenceModel(new ModelStep(null, [Roll, Search]), new ModelStep("Done", []));
        var tools = new RecordingTools(journal) { FailOnCall = 2 };
        var loop = new DurableToolLoop(journal, model, tools);
        var action = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.RunAsync(action));
        Assert.Single(journal.Steps);
        Assert.Single(journal.Results);
        tools.FailOnCall = null;
        Assert.Equal("Done", await loop.RunAsync(action));
        Assert.Equal("Done", await loop.RunAsync(action));
        Assert.Equal(2, model.Calls);
        Assert.Equal(3, tools.Calls);
        Assert.Equal("result-1", journal.Results[(action, "tool:0:0")]);
    }

    [Theory]
    [InlineData("rollDice", """{"formula":"21d6","reason":"attack"}""")]
    [InlineData("rollDice", """{"formula":"1d20","reason":" "}""")]
    [InlineData("searchRules", """{"query":"x","extra":"y"}""")]
    [InlineData("searchRules", """{"query":"x","query":"y"}""")]
    [InlineData("unknown", "{}")]
    public async Task RejectsInvalidCallsBeforePersistingOrExecuting(string name, string arguments)
    {
        var journal = new MemoryJournal();
        var tools = new RecordingTools(journal);
        var model = new SequenceModel(new ModelStep(null, [new ToolCall("id", "function", name, arguments)]));
        await Assert.ThrowsAnyAsync<Exception>(() => new DurableToolLoop(journal, model, tools).RunAsync(Guid.NewGuid()));
        Assert.Empty(journal.Steps);
        Assert.Equal(0, tools.Calls);
    }

    [Fact]
    public async Task RejectsMoreThanFourCallsOfOneKind()
    {
        var journal = new MemoryJournal();
        var tools = new RecordingTools(journal);
        var model = new SequenceModel(new ModelStep(null, [Roll, Roll, Roll, Roll, Roll]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DurableToolLoop(journal, model, tools).RunAsync(Guid.NewGuid()));
        Assert.Empty(journal.Steps);
        Assert.Equal(0, tools.Calls);
    }

    [Fact]
    public async Task StopsAfterSixModelRounds()
    {
        var journal = new MemoryJournal();
        var model = new SequenceModel(
            new ModelStep(null, [Roll]), new ModelStep(null, [Roll]),
            new ModelStep(null, [Roll]), new ModelStep(null, [Roll]),
            new ModelStep(null, [Search]), new ModelStep(null, [Search]));
        var tools = new RecordingTools(journal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DurableToolLoop(journal, model, tools).RunAsync(Guid.NewGuid()));
        Assert.Equal(6, model.Calls);
    }

    [Fact]
    public async Task UsesWinningDecisionWhenAnotherWriterRecordedFirst()
    {
        var saved = new ModelStep("Already completed", []);
        var journal = new MemoryJournal { WinningStep = saved };
        var model = new SequenceModel(new ModelStep(null, [Roll]));
        var tools = new RecordingTools(journal);
        Assert.Equal("Already completed", await new DurableToolLoop(journal, model, tools).RunAsync(Guid.NewGuid()));
        Assert.Equal(0, tools.Calls);
    }

    [Fact]
    public async Task DoesNotExecuteWhenDecisionCannotBeCommitted()
    {
        var journal = new MemoryJournal { FailStepWrite = true };
        var tools = new RecordingTools(journal);
        var model = new SequenceModel(new ModelStep(null, [Roll]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DurableToolLoop(journal, model, tools).RunAsync(Guid.NewGuid()));
        Assert.Equal(0, tools.Calls);
    }

    [Fact]
    public async Task InvalidSavedDecisionFailsBeforeCallingModelOrTools()
    {
        var action = Guid.NewGuid();
        var journal = new MemoryJournal();
        journal.Steps[(action, 0)] = new ModelStep(null, [new ToolCall("id", "function", "rollDice", "not-json")]);
        var model = new SequenceModel();
        var tools = new RecordingTools(journal);
        await Assert.ThrowsAsync<IncompatibleReplayException>(() => new DurableToolLoop(journal, model, tools).RunAsync(action));
        Assert.Equal(0, model.Calls);
        Assert.Equal(0, tools.Calls);
    }

    [Fact]
    public async Task RealDiceAndRulesReplayAfterInterruption()
    {
        var journal = new MemoryJournal();
        var model = new SequenceModel(new ModelStep(null, [Roll, Search]), new ModelStep("Done", []));
        var tools = new InterruptingCampaignTools();
        var action = Guid.NewGuid();
        var loop = new DurableToolLoop(journal, model, tools);
        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.RunAsync(action));
        var roll = journal.Results[(action, "tool:0:0")];
        Assert.Equal("Done", await loop.RunAsync(action));
        Assert.Equal(roll, journal.Results[(action, "tool:0:0")]);
        Assert.Equal(1, tools.Rolls);
        Assert.Contains("source", journal.Results[(action, "tool:0:1")]);
    }

    private sealed class InterruptingCampaignTools : IRestrictedTools
    {
        private readonly CampaignTools tools = new(Path.Combine(AppContext.BaseDirectory, "srd"));
        private bool interrupted;
        public int Rolls { get; private set; }
        public Task<string> ExecuteAsync(ToolCall call, CancellationToken ct)
        {
            if (call.Name == "rollDice")
                Rolls++;
            else if (!interrupted)
            {
                interrupted = true;
                throw new InvalidOperationException("Simulated interruption.");
            }
            return tools.ExecuteAsync(call, ct);
        }
    }

    internal sealed class MemoryJournal : IDurableJournal
    {
        public Dictionary<(Guid, int), ModelStep> Steps { get; } = [];
        public Dictionary<(Guid, string), string> Results { get; } = [];
        public ModelStep? WinningStep { get; init; }
        public bool FailStepWrite { get; init; }
        public Task EnsureReplaySafeAsync(Guid id, CancellationToken ct) => Task.CompletedTask;
        public Task<ModelStep?> FindStepAsync(Guid id, int round, CancellationToken ct) =>
            Task.FromResult(Steps.GetValueOrDefault((id, round)));
        public Task<ModelStep> RecordStepAsync(Guid id, int round, ModelStep step, CancellationToken ct)
        {
            if (FailStepWrite)
                throw new InvalidOperationException("Simulated journal failure.");
            Steps.TryAdd((id, round), WinningStep ?? step);
            return Task.FromResult(Steps[(id, round)]);
        }
        public Task<string?> FindResultAsync(Guid id, string key, CancellationToken ct) =>
            Task.FromResult(Results.GetValueOrDefault((id, key)));
        public Task<string> RecordResultAsync(Guid id, string key, string type, string request, string result, CancellationToken ct)
        {
            Results.TryAdd((id, key), result);
            return Task.FromResult(Results[(id, key)]);
        }
    }

    private sealed class SequenceModel(params ModelStep[] steps) : IModelDecisions
    {
        public int Calls { get; private set; }
        public Task<ModelStep> DecideAsync(IReadOnlyList<CompletedRound> history, CancellationToken ct) =>
            Task.FromResult(steps[Calls++]);
    }

    internal sealed class RecordingTools(MemoryJournal journal) : IRestrictedTools
    {
        public int Calls { get; private set; }
        public int? FailOnCall { get; set; }
        public Task<string> ExecuteAsync(ToolCall call, CancellationToken ct)
        {
            Assert.NotEmpty(journal.Steps);
            Calls++;
            if (Calls == FailOnCall)
                throw new InvalidOperationException("Simulated interruption.");
            return Task.FromResult($"result-{Calls}");
        }
    }
}
