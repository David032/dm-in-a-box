using System.Text.Json;
using DmInABox.AgentProof;

namespace DmInABox.AgentProof.Tests;

public class CampaignToolsTests
{
    private static CampaignTools CreateTools() => new(Path.Combine(AppContext.BaseDirectory, "srd"));

    [Fact]
    public async Task RollsBoundedDiceWithJavaCompatibleShape()
    {
        var result = await CreateTools().ExecuteAsync(new ToolCall("id", "function", "rollDice",
            """{"formula":"2D6 +2","reason":"attack"}"""), default);
        using var json = JsonDocument.Parse(result);
        Assert.Equal("2d6+2", json.RootElement.GetProperty("formula").GetString());
        var dice = json.RootElement.GetProperty("dice").EnumerateArray().Select(die => die.GetInt32()).ToArray();
        Assert.Equal(2, dice.Length);
        Assert.All(dice, die => Assert.InRange(die, 1, 6));
        Assert.Equal(dice.Sum() + 2, json.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task SearchesPinnedCorpusWithSourceAndHeading()
    {
        var result = await CreateTools().ExecuteAsync(new ToolCall("id", "function", "searchRules",
            """{"query":"opportunity attacks"}"""), default);
        using var json = JsonDocument.Parse(result);
        Assert.NotEmpty(json.RootElement.EnumerateArray());
        Assert.Contains(json.RootElement.EnumerateArray(), hit =>
            hit.GetProperty("heading").GetString()!.Contains("Opportunity Attack", StringComparison.OrdinalIgnoreCase)
            && hit.GetProperty("source").GetString()!.EndsWith(".md", StringComparison.Ordinal));
        Assert.All(json.RootElement.EnumerateArray(), hit => Assert.InRange(hit.GetProperty("excerpt").GetString()!.Length, 1, 1100));
    }

    [Fact]
    public async Task RejectsInvalidDirectCalls()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateTools().ExecuteAsync(
            new ToolCall("id", "function", "rollDice", """{"formula":"1d1001","reason":"attack"}"""), default));
    }
}
