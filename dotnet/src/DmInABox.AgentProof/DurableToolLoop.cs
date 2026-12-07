using System.Text.Json;
using System.Text.RegularExpressions;

namespace DmInABox.AgentProof;

/// <summary>A model decision in the Java application's journal format.</summary>
public sealed record ModelStep(string? Text, IReadOnlyList<ToolCall> Calls);

/// <summary>A proposed tool call in the Java application's journal format.</summary>
public sealed record ToolCall(string Id, string Type, string Name, string Arguments);

/// <summary>Indicates that a saved action cannot be safely replayed by this application.</summary>
public sealed class IncompatibleReplayException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>Persists decisions and results independently of a model session.</summary>
/// <remarks>Implementations must commit each write before returning and return the winning value on conflict.</remarks>
public interface IDurableJournal
{
    /// <summary>Rejects legacy or incomplete journals that cannot be replayed safely.</summary>
    Task EnsureReplaySafeAsync(Guid actionId, CancellationToken cancellationToken);
    /// <summary>Reads a previously committed model decision.</summary>
    Task<ModelStep?> FindStepAsync(Guid actionId, int round, CancellationToken cancellationToken);
    /// <summary>Commits a decision once, returning the committed value.</summary>
    Task<ModelStep> RecordStepAsync(Guid actionId, int round, ModelStep step, CancellationToken cancellationToken);
    /// <summary>Reads a previously committed tool result.</summary>
    Task<string?> FindResultAsync(Guid actionId, string key, CancellationToken cancellationToken);
    /// <summary>Commits a tool result once, returning the committed value.</summary>
    Task<string> RecordResultAsync(Guid actionId, string key, string type, string request, string result, CancellationToken cancellationToken);
}

/// <summary>One previously completed model round and its tool results.</summary>
public sealed record CompletedRound(ModelStep Step, IReadOnlyList<string> Results);

/// <summary>Supplies decisions without automatically invoking tools.</summary>
public interface IModelDecisions
{
    /// <summary>Requests one decision using all earlier decisions and their results.</summary>
    Task<ModelStep> DecideAsync(IReadOnlyList<CompletedRound> history, CancellationToken cancellationToken);
}

/// <summary>Executes the two restricted tools after their requests are validated.</summary>
public interface IRestrictedTools
{
    /// <summary>Executes a validated dice or rules request.</summary>
    Task<string> ExecuteAsync(ToolCall call, CancellationToken cancellationToken);
}

/// <summary>Runs a manually invoked, journal-first tool loop for the rebuild proof.</summary>
public sealed class DurableToolLoop(IDurableJournal journal, IModelDecisions model, IRestrictedTools tools)
{
    internal static readonly Regex Formula = new(@"\A([0-9]{1,2})d([0-9]{1,4})([+-][0-9]{1,4})?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Replays committed rounds and invokes only tools whose outcomes are not already committed.</summary>
    public async Task<string> RunAsync(Guid actionId, CancellationToken cancellationToken = default)
    {
        await journal.EnsureReplaySafeAsync(actionId, cancellationToken);
        var history = new List<CompletedRound>();
        var rolls = 0;
        var searches = 0;
        for (var round = 0; round < 6; round++)
        {
            var step = await journal.FindStepAsync(actionId, round, cancellationToken);
            if (step is null)
            {
                step = await model.DecideAsync(history, cancellationToken);
                Validate(step, rolls, searches);
                step = await journal.RecordStepAsync(actionId, round, step, cancellationToken);
            }
            try
            {
                Validate(step, rolls, searches);
            }
            catch (Exception exception) when (exception is InvalidOperationException or JsonException)
            {
                throw new IncompatibleReplayException("The saved model step cannot be safely replayed.", exception);
            }
            rolls += step.Calls.Count(c => c.Name == "rollDice");
            searches += step.Calls.Count(c => c.Name == "searchRules");
            if (step.Calls.Count == 0)
                return step.Text!;

            var results = new List<string>();
            for (var i = 0; i < step.Calls.Count; i++)
            {
                var call = step.Calls[i];
                var key = $"tool:{round}:{i}";
                var result = await journal.FindResultAsync(actionId, key, cancellationToken);
                if (result is null)
                {
                    result = await tools.ExecuteAsync(call, cancellationToken);
                    result = await journal.RecordResultAsync(actionId, key,
                        call.Name == "rollDice" ? "DICE_ROLL" : "SRD_SEARCH",
                        JournalRequest(call), result, cancellationToken);
                }
                results.Add(result);
            }
            history.Add(new CompletedRound(step, results));
        }
        throw new InvalidOperationException("The DM exceeded the tool-call round limit.");
    }

    private static string JournalRequest(ToolCall call)
    {
        using var args = JsonDocument.Parse(call.Arguments);
        if (call.Name == "searchRules")
            return args.RootElement.GetProperty("query").GetString()!;
        return JsonSerializer.Serialize(new
        {
            formula = args.RootElement.GetProperty("formula").GetString()!.Replace(" ", "").ToLowerInvariant(),
            reason = args.RootElement.GetProperty("reason").GetString()
        });
    }

    internal static void Validate(ModelStep step, int rolls, int searches)
    {
        if (step.Calls is null || step.Calls.Count > 8 || step.Calls.Any(call => call is null) || step.Text?.Length > 5000 ||
            (step.Calls.Count == 0 && string.IsNullOrWhiteSpace(step.Text)))
            throw new InvalidOperationException("Invalid model step.");
        if (rolls + step.Calls.Count(c => c.Name == "rollDice") > 4 ||
            searches + step.Calls.Count(c => c.Name == "searchRules") > 4)
            throw new InvalidOperationException("The DM requested too many tools.");
        foreach (var call in step.Calls)
        {
            if (call is null || string.IsNullOrWhiteSpace(call.Id) || call.Arguments is null || call.Arguments.Length > 2048)
                throw new InvalidOperationException("Malformed tool call.");
            using var json = JsonDocument.Parse(call.Arguments);
            var args = json.RootElement;
            if (args.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Malformed tool arguments.");
            var properties = args.EnumerateObject().ToArray();
            if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length)
                throw new InvalidOperationException("Duplicate tool arguments.");
            if (call.Name == "rollDice" && properties.Length == 2 &&
                args.TryGetProperty("formula", out var formula) && formula.ValueKind == JsonValueKind.String &&
                args.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String)
            {
                var match = Formula.Match(formula.GetString()!.Replace(" ", ""));
                var explanation = reason.GetString();
                if (!match.Success || int.Parse(match.Groups[1].Value) is < 1 or > 20 ||
                    int.Parse(match.Groups[2].Value) is < 2 or > 1000 ||
                    (match.Groups[3].Success && Math.Abs(int.Parse(match.Groups[3].Value)) > 1000) ||
                    string.IsNullOrWhiteSpace(explanation) || explanation.Length > 160)
                    throw new InvalidOperationException("Invalid dice request.");
            }
            else if (call.Name == "searchRules" && properties.Length == 1 &&
                     args.TryGetProperty("query", out var query) && query.ValueKind == JsonValueKind.String &&
                     !string.IsNullOrWhiteSpace(query.GetString()) && query.GetString()!.Length <= 500)
            {
                continue;
            }
            else
                throw new InvalidOperationException("Unknown tool or invalid tool arguments.");
        }
    }
}
