using System.Text.RegularExpressions;

namespace DmInABox.Foundation;

/// <summary>A bounded, server-validated game-state change proposed by the Dungeon Master.</summary>
public sealed record GameEffect(string? Type, int Amount, string? Operation, string? Key, string? Value);

/// <summary>The mutable campaign state used to validate an action's proposed effects.</summary>
public sealed record GameState(int HitPoints, int MaxHitPoints, IReadOnlyList<string> Inventory,
    IReadOnlyDictionary<string, string> Facts, string EncounterState);

/// <summary>Validates and applies the current application's allowed campaign effects.</summary>
public static class GameEffects
{
    private static readonly Regex FactKey = new(@"\A[\p{L}\p{N}_. -]{1,60}\z", RegexOptions.CultureInvariant);

    /// <summary>Returns a new state without changing the original, or rejects any invalid effect.</summary>
    public static GameState Apply(GameState state, IReadOnlyList<GameEffect>? effects)
    {
        effects ??= [];
        if (effects.Count > 10 || effects.Any(effect => effect is null || effect.Type is null))
            throw new ArgumentException("DM proposed too many or malformed campaign effects.");
        var hp = state.HitPoints;
        var inventory = state.Inventory.ToList();
        var facts = new Dictionary<string, string>(state.Facts, StringComparer.Ordinal);
        var encounter = state.EncounterState;
        foreach (var effect in effects)
        {
            switch (effect.Type)
            {
                case "damage":
                case "heal":
                    if (effect.Amount is < 1 or > 100)
                        throw new ArgumentException("DM proposed an invalid hit-point change.");
                    hp = effect.Type == "damage" ? Math.Max(0, hp - effect.Amount) :
                        Math.Min(state.MaxHitPoints, hp + effect.Amount);
                    break;
                case "inventory_add":
                    var added = RequireItem(effect.Value);
                    if (inventory.Count >= 50)
                        throw new ArgumentException("Character inventory is full.");
                    inventory.Add(added);
                    break;
                case "inventory_remove":
                    var removed = RequireItem(effect.Value);
                    if (inventory.RemoveAll(item => string.Equals(item, removed, StringComparison.OrdinalIgnoreCase)) == 0)
                        throw new ArgumentException("DM tried to remove an item not in the character inventory.");
                    break;
                case "fact":
                    if (effect.Key is null || !FactKey.IsMatch(effect.Key) || effect.Value is null ||
                        effect.Value.Length > 400 || (!facts.ContainsKey(effect.Key) && facts.Count >= 50))
                        throw new ArgumentException("DM proposed an invalid campaign fact.");
                    facts[effect.Key] = effect.Value;
                    break;
                case "encounter":
                    if (effect.Value is not ("NOT_STARTED" or "IN_PROGRESS" or "COMPLETED"))
                        throw new ArgumentException("Encounter state must be NOT_STARTED, IN_PROGRESS, or COMPLETED.");
                    encounter = effect.Value;
                    break;
                default:
                    throw new ArgumentException("DM proposed an unsupported campaign effect.");
            }
        }
        return new GameState(hp, state.MaxHitPoints, inventory, facts, encounter);
    }

    private static string RequireItem(string? item)
    {
        if (string.IsNullOrWhiteSpace(item) || item.Length > 100 || item.Contains('\r') || item.Contains('\n'))
            throw new ArgumentException("Inventory item must be between 1 and 100 characters.");
        return item.Trim();
    }
}
