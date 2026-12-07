using System.ComponentModel;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace DmInABox.AgentProof;

/// <summary>Requests one model decision through an agent without automatic tool invocation.</summary>
public sealed class AgentDecisions : IModelDecisions
{
    private readonly ChatClientAgent agent;
    private readonly string prompt;

    /// <summary>Creates a decision source around an undecorated Ollama-compatible chat client.</summary>
    /// <remarks>The supplied client must not have function-invocation middleware.</remarks>
    public AgentDecisions(IChatClient client, string prompt, string? instructions = null)
    {
        this.prompt = prompt;
        agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            UseProvidedChatClientAsIs = true,
            ChatOptions = new ChatOptions
            {
                Instructions = instructions,
                Temperature = 0.3f,
                Tools =
                [
                    AIFunctionFactory.Create(RollDice, "rollDice", "Roll bounded dice."),
                    AIFunctionFactory.Create(SearchRules, "searchRules", "Search the local rules corpus.")
                ]
            }
        });
    }

    /// <inheritdoc />
    public async Task<ModelStep> DecideAsync(IReadOnlyList<CompletedRound> history, CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage> { new(ChatRole.User, prompt) };
        foreach (var round in history)
        {
            var contents = new List<AIContent>();
            if (!string.IsNullOrEmpty(round.Step.Text))
                contents.Add(new TextContent(round.Step.Text));
            foreach (var call in round.Step.Calls)
            {
                var args = JsonSerializer.Deserialize<Dictionary<string, object?>>(call.Arguments)
                    ?? throw new InvalidOperationException("Invalid stored tool arguments.");
                contents.Add(new FunctionCallContent(call.Id, call.Name, args));
            }
            messages.Add(new ChatMessage(ChatRole.Assistant, contents));
            messages.Add(new ChatMessage(ChatRole.Tool, round.Step.Calls.Select((call, i) =>
                (AIContent)new FunctionResultContent(call.Id, round.Results[i])).ToList()));
        }

        var response = await agent.RunAsync(messages, cancellationToken: cancellationToken);
        var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .Select((call, i) => new ToolCall(
                string.IsNullOrWhiteSpace(call.CallId) ? $"call-{history.Count}-{i}" : call.CallId,
                "function", call.Name, JsonSerializer.Serialize(call.Arguments)))
            .ToArray();
        return new ModelStep(response.Text, calls);
    }

    private static string RollDice([Description("Dice expression, for example 1d20+2")] string formula,
        [Description("Brief reason for this roll")] string reason) =>
        throw new InvalidOperationException("Automatic tool invocation is disabled.");

    private static string SearchRules([Description("Short rules question")] string query) =>
        throw new InvalidOperationException("Automatic tool invocation is disabled.");
}
