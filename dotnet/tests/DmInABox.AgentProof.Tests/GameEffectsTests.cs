using DmInABox.Foundation;

namespace DmInABox.AgentProof.Tests;

public class GameEffectsTests
{
    [Fact]
    public void AppliesBoundedEffectsWithoutMutatingOriginalState()
    {
        var state = new GameState(4, 10, ["Torch", "torch"], new Dictionary<string, string>(), "NOT_STARTED");
        var updated = GameEffects.Apply(state,
        [
            new("damage", 10, null, null, null),
            new("heal", 3, null, null, null),
            new("inventory_remove", 0, null, null, "TORCH"),
            new("inventory_add", 0, null, null, "Rope"),
            new("fact", 0, null, "Gate", "Open"),
            new("encounter", 0, null, null, "IN_PROGRESS")
        ]);
        Assert.Equal(3, updated.HitPoints);
        Assert.Equal(["Rope"], updated.Inventory);
        Assert.Equal("Open", updated.Facts["Gate"]);
        Assert.Equal("IN_PROGRESS", updated.EncounterState);
        Assert.Equal(4, state.HitPoints);
        Assert.Equal(2, state.Inventory.Count);
        Assert.Empty(state.Facts);
    }

    [Theory]
    [InlineData("damage", 101, null)]
    [InlineData("inventory_remove", 0, "missing")]
    [InlineData("inventory_add", 0, "bad\nitem")]
    [InlineData("encounter", 0, "INVALID")]
    [InlineData("unknown", 0, null)]
    public void RejectsInvalidEffects(string type, int amount, string? value)
    {
        var state = new GameState(5, 10, [], new Dictionary<string, string>(), "NOT_STARTED");
        Assert.Throws<ArgumentException>(() => GameEffects.Apply(state, [new(type, amount, null, null, value)]));
    }
}
