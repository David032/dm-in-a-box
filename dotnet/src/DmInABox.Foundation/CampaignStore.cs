using System.Data;
using System.Text.Json;
using Npgsql;

namespace DmInABox.Foundation;

/// <summary>A player character's visible, persisted state.</summary>
public sealed record CharacterSheet(string Name, string Species, string ClassName, int Level, int HitPoints,
    int MaxHitPoints, IReadOnlyList<string> Inventory);

/// <summary>A durable tool result associated with an action.</summary>
public sealed record ToolOutcome(string ToolKey, string ToolType, string Request, string Result, DateTimeOffset CreatedAt);

/// <summary>A chronological forum post and its processing status.</summary>
public sealed record CampaignPost(Guid Id, Guid ActionId, long Sequence, string Author, string Content,
    string? Response, string Status, string? FailureMessage, IReadOnlyList<ToolOutcome> Tools, DateTimeOffset CreatedAt);

/// <summary>A player-requested correction's audit entry.</summary>
public sealed record CorrectionAudit(long Sequence, string FieldName, string OldValue, string NewValue, DateTimeOffset CreatedAt);

/// <summary>A consistent read-only snapshot of the campaign and character.</summary>
public sealed record CampaignView(Guid Id, string Name, CharacterSheet Character, string EncounterState,
    IReadOnlyDictionary<string, string> Facts, IReadOnlyList<CampaignPost> Posts, IReadOnlyList<CorrectionAudit> Corrections);

/// <summary>Creates and reads the single persistent campaign.</summary>
public sealed class CampaignStore(NpgsqlDataSource dataSource)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Creates the single campaign, initial character and setup post in one transaction.</summary>
    public async Task CreateAsync(string campaignName, string characterName, string species, string className, int hitPoints,
        CancellationToken cancellationToken = default)
    {
        RequireText(campaignName, 100, nameof(campaignName));
        RequireText(characterName, 100, nameof(characterName));
        RequireText(species, 80, nameof(species));
        RequireText(className, 80, nameof(className));
        if (hitPoints is < 1 or > 1000)
            throw new ArgumentException("Starting hit points must be between 1 and 1000.", nameof(hitPoints));
        var campaign = Guid.NewGuid();
        var action = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            INSERT INTO campaign (id, campaign_slot, name) VALUES (@campaign, 1, @campaignName);
            INSERT INTO character_sheet (campaign_id, name, species, class_name, level, hit_points, max_hit_points, inventory)
            VALUES (@campaign, @characterName, @species, @className, 1, @hp, @hp, @inventory);
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, status)
            VALUES (@action, @campaign, 0, @key, 'PLAYER', 'Character setup', 'COMPLETED');
            INSERT INTO campaign_post (id, action_id, campaign_id, sequence, author, content, response, status)
            VALUES (@post, @action, @campaign, 0, 'PLAYER', 'Character setup',
                    'Your campaign is ready. Tell me what you do.', 'COMPLETED');
            """, connection, transaction);
        command.Parameters.AddWithValue("campaign", campaign);
        command.Parameters.AddWithValue("campaignName", campaignName.Trim());
        command.Parameters.AddWithValue("characterName", characterName.Trim());
        command.Parameters.AddWithValue("species", species.Trim());
        command.Parameters.AddWithValue("className", className.Trim());
        command.Parameters.AddWithValue("hp", hitPoints);
        command.Parameters.AddWithValue("inventory", JsonSerializer.Serialize(new[] { "Traveler's clothes", "Rations" }, JsonOptions));
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("key", "setup:" + campaign);
        command.Parameters.AddWithValue("post", Guid.NewGuid());
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Reads the campaign, timeline, journal and correction audit, or returns null before setup.</summary>
    public async Task<CampaignView?> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        Guid campaign;
        string name, encounter;
        Dictionary<string, string> facts;
        CharacterSheet character;
        await using (var command = new NpgsqlCommand("""
            SELECT c.id, c.name, c.encounter_state, c.facts, s.name, s.species, s.class_name,
                   s.level, s.hit_points, s.max_hit_points, s.inventory
            FROM campaign c LEFT JOIN character_sheet s ON s.campaign_id = c.id WHERE c.campaign_slot = 1
            """, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                return null;
            if (reader.IsDBNull(4))
                throw new InvalidOperationException("The campaign character is missing.");
            campaign = reader.GetGuid(0);
            name = reader.GetString(1);
            encounter = reader.GetString(2);
            facts = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3), JsonOptions)
                ?? throw new InvalidOperationException("Campaign facts are invalid.");
            var inventory = JsonSerializer.Deserialize<List<string>>(reader.GetString(10), JsonOptions)
                ?? throw new InvalidOperationException("Character inventory is invalid.");
            character = new CharacterSheet(reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), inventory);
        }
        var outcomes = new Dictionary<Guid, List<ToolOutcome>>();
        await using (var command = new NpgsqlCommand("""
            SELECT j.action_id, j.tool_key, j.tool_type, j.request, j.result, j.created_at
            FROM action_journal j JOIN campaign_action a ON a.id = j.action_id
            WHERE a.campaign_id = @campaign ORDER BY j.created_at, j.tool_key
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("campaign", campaign);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var action = reader.GetGuid(0);
                if (!outcomes.TryGetValue(action, out var tools))
                    outcomes[action] = tools = [];
                tools.Add(new ToolOutcome(reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
            }
        }
        var posts = new List<CampaignPost>();
        await using (var command = new NpgsqlCommand("""
            SELECT id, action_id, sequence, author, content, response, status, failure_message, created_at
            FROM campaign_post WHERE campaign_id = @campaign ORDER BY sequence
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("campaign", campaign);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var action = reader.GetGuid(1);
                posts.Add(new CampaignPost(reader.GetGuid(0), action, reader.GetInt64(2), reader.GetString(3),
                    reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    outcomes.TryGetValue(action, out var tools) ? tools : [], reader.GetFieldValue<DateTimeOffset>(8)));
            }
        }
        var corrections = new List<CorrectionAudit>();
        await using (var command = new NpgsqlCommand("""
            SELECT a.sequence, c.field_name, c.old_value, c.new_value, c.created_at
            FROM character_correction c JOIN campaign_action a ON a.id = c.action_id
            WHERE c.campaign_id = @campaign ORDER BY a.sequence DESC
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("campaign", campaign);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                corrections.Add(new CorrectionAudit(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }
        await transaction.CommitAsync(cancellationToken);
        return new CampaignView(campaign, name, character, encounter, facts, posts, corrections);
    }

    private static void RequireText(string value, int maxLength, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
            throw new ArgumentException($"Value must contain between 1 and {maxLength} characters.", name);
    }
}
