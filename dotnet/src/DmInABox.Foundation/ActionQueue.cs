using Npgsql;
using System.Text.Json;

namespace DmInABox.Foundation;

/// <summary>A claimed campaign action, retaining its original Java-compatible identifiers and payload.</summary>
public sealed record ClaimedAction(Guid Id, Guid CampaignId, long Sequence, string Kind, string Input, string? Payload);

/// <summary>Persists and claims ordered campaign actions for a single application worker.</summary>
/// <remarks>This queue does not start a worker.</remarks>
public sealed class ActionQueue(NpgsqlDataSource dataSource)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    /// <summary>Enqueues a player action once, returning the original identifier for duplicate keys.</summary>
    public async Task<Guid> SubmitPlayerActionAsync(string idempotencyKey, string content, CancellationToken cancellationToken = default)
    {
        ValidateSubmission(idempotencyKey, content);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var campaign = await LockCampaignAsync(connection, transaction, cancellationToken);
        var action = await EnqueueAsync(connection, transaction, campaign, idempotencyKey, "PLAYER",
            content.Trim(), null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return action;
    }

    /// <summary>Enqueues an ordered correction after validating it against the current character.</summary>
    public async Task<Guid> SubmitCorrectionAsync(string idempotencyKey, string field, string value, string reason,
        CancellationToken cancellationToken = default)
    {
        ValidateSubmission(idempotencyKey, reason);
        if (string.IsNullOrWhiteSpace(value) || value.Length > 500 ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ArgumentException("Correction fields must contain between 1 and 500 characters.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var campaign = await LockCampaignAsync(connection, transaction, cancellationToken);
        var state = await ReadStateAsync(connection, transaction, campaign, cancellationToken);
        CorrectionValue(field, value, state);
        var payload = JsonSerializer.Serialize(new { field, value = value.Trim() }, JsonOptions);
        var description = $"Correction request for {field} ({value.Trim()}): {reason.Trim()}";
        var action = await EnqueueAsync(connection, transaction, campaign, idempotencyKey, "CORRECTION",
            description, payload, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return action;
    }

    private static async Task<Guid> EnqueueAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid campaign,
        string idempotencyKey, string kind, string content, string? payload, CancellationToken cancellationToken)
    {
        await using (var existing = new NpgsqlCommand(
            "SELECT id FROM campaign_action WHERE campaign_id = @campaign AND idempotency_key = @key", connection, transaction))
        {
            existing.Parameters.AddWithValue("campaign", campaign);
            existing.Parameters.AddWithValue("key", idempotencyKey);
            if (await existing.ExecuteScalarAsync(cancellationToken) is Guid id)
                return id;
        }
        long sequence;
        await using (var next = new NpgsqlCommand(
            "SELECT coalesce(max(sequence), 0) + 1 FROM campaign_action WHERE campaign_id = @campaign", connection, transaction))
        {
            next.Parameters.AddWithValue("campaign", campaign);
            sequence = (long)(await next.ExecuteScalarAsync(cancellationToken))!;
        }
        var action = Guid.NewGuid();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, payload, status)
            VALUES (@action, @campaign, @sequence, @key, @kind, @content, @payload, 'PENDING');
            INSERT INTO campaign_post (id, action_id, campaign_id, sequence, author, content, status)
            VALUES (@post, @action, @campaign, @sequence, 'PLAYER', @content, 'PENDING');
            """, connection, transaction);
        insert.Parameters.AddWithValue("action", action);
        insert.Parameters.AddWithValue("campaign", campaign);
        insert.Parameters.AddWithValue("sequence", sequence);
        insert.Parameters.AddWithValue("key", idempotencyKey);
        insert.Parameters.AddWithValue("kind", kind);
        insert.Parameters.AddWithValue("content", content);
        insert.Parameters.AddWithValue("payload", NpgsqlTypes.NpgsqlDbType.Text, (object?)payload ?? DBNull.Value);
        insert.Parameters.AddWithValue("post", Guid.NewGuid());
        await insert.ExecuteNonQueryAsync(cancellationToken);
        return action;
    }

    /// <summary>Claims the earliest pending action only when all earlier actions completed.</summary>
    public async Task<ClaimedAction?> ClaimNextAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        ClaimedAction? result;
        await using (var select = new NpgsqlCommand("""
            SELECT a.id, a.campaign_id, a.sequence, a.kind, a.input, a.payload
            FROM campaign_action a
            WHERE a.status = 'PENDING' AND NOT EXISTS (
                SELECT 1 FROM campaign_action earlier
                WHERE earlier.campaign_id = a.campaign_id AND earlier.sequence < a.sequence
                  AND earlier.status <> 'COMPLETED'
            )
            ORDER BY a.sequence LIMIT 1 FOR UPDATE SKIP LOCKED
            """, connection, transaction))
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
        {
            result = await reader.ReadAsync(cancellationToken)
                ? new ClaimedAction(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2),
                    reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5))
                : null;
        }
        if (result is not null)
        {
            await using var update = new NpgsqlCommand("""
                UPDATE campaign_action SET status = 'PROCESSING', attempts = attempts + 1, updated_at = now() WHERE id = @id;
                UPDATE campaign_post SET status = 'PROCESSING', updated_at = now() WHERE action_id = @id;
                """, connection, transaction);
            update.Parameters.AddWithValue("id", result.Id);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 2)
                throw new InvalidOperationException("The action and post could not both be claimed.");
        }
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>Marks a processing action failed without discarding its journal.</summary>
    public async Task FailAsync(Guid actionId, string publicMessage, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicMessage) || publicMessage.Length > 500)
            throw new ArgumentException("A failure message must contain between 1 and 500 characters.", nameof(publicMessage));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var update = new NpgsqlCommand("""
            UPDATE campaign_action SET status = 'FAILED', failure_message = @message, updated_at = now()
                WHERE id = @id AND status = 'PROCESSING';
            UPDATE campaign_post SET status = 'FAILED', failure_message = @message, response = @message, updated_at = now()
                WHERE action_id = @id AND status = 'PROCESSING';
            """, connection, transaction);
        update.Parameters.AddWithValue("message", publicMessage);
        update.Parameters.AddWithValue("id", actionId);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 2)
            throw new InvalidOperationException("The processing action and post could not both be marked failed.");
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Requeues a failed action while retaining its original journal entries.</summary>
    public async Task RetryAsync(Guid actionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockCampaignAsync(connection, transaction, cancellationToken);
        await using var update = new NpgsqlCommand("""
            UPDATE campaign_action SET status = 'PENDING', updated_at = now() WHERE id = @id AND status = 'FAILED';
            UPDATE campaign_post SET status = 'PENDING', response = 'Retry queued; previous failure is retained.', updated_at = now()
                WHERE action_id = @id AND status = 'FAILED';
            """, connection, transaction);
        update.Parameters.AddWithValue("id", actionId);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 2)
            throw new InvalidOperationException("The failed action and post could not both be retried.");
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Requeues interrupted work after the previous single worker has stopped.</summary>
    public async Task RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var update = new NpgsqlCommand("""
            UPDATE campaign_action SET status = 'PENDING', updated_at = now() WHERE status = 'PROCESSING';
            UPDATE campaign_post SET status = 'PENDING', updated_at = now(),
                response = 'Recovered after an interrupted processing attempt.' WHERE status = 'PROCESSING';
            """, connection, transaction);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Atomically publishes a validated narrative, game-state changes and their audit entry.</summary>
    public async Task CompletePlayerActionAsync(Guid actionId, string response, IReadOnlyList<GameEffect>? effects,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(response) || response.Length > 10000)
            throw new ArgumentException("DM response must contain between 1 and 10000 characters.", nameof(response));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid campaign;
        await using (var select = new NpgsqlCommand("""
            SELECT campaign_id FROM campaign_action WHERE id = @id AND status = 'PROCESSING' AND kind = 'PLAYER' FOR UPDATE
            """, connection, transaction))
        {
            select.Parameters.AddWithValue("id", actionId);
            campaign = await select.ExecuteScalarAsync(cancellationToken) is Guid id
                ? id : throw new InvalidOperationException("The player action is not processing.");
        }
        var original = await ReadStateAsync(connection, transaction, campaign, cancellationToken);
        var updated = GameEffects.Apply(original, effects);
        await using (var update = new NpgsqlCommand("""
            UPDATE character_sheet SET hit_points = @hp, inventory = @inventory, updated_at = now() WHERE campaign_id = @campaign;
            UPDATE campaign SET facts = @facts, encounter_state = @encounter WHERE id = @campaign;
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("hp", updated.HitPoints);
            update.Parameters.AddWithValue("inventory", JsonSerializer.Serialize(updated.Inventory, JsonOptions));
            update.Parameters.AddWithValue("campaign", campaign);
            update.Parameters.AddWithValue("facts", JsonSerializer.Serialize(updated.Facts, JsonOptions));
            update.Parameters.AddWithValue("encounter", updated.EncounterState);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 2)
                throw new InvalidOperationException("The campaign state could not be updated.");
        }
        await using (var journal = new NpgsqlCommand("""
            INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
            VALUES (@action, 'campaign-update', 'CAMPAIGN_UPDATE', @request, @result)
            ON CONFLICT (action_id, tool_key) DO NOTHING
            """, connection, transaction))
        {
            journal.Parameters.AddWithValue("action", actionId);
            journal.Parameters.AddWithValue("request", JsonSerializer.Serialize(effects ?? [], JsonOptions));
            journal.Parameters.AddWithValue("result", JsonSerializer.Serialize(new
            {
                updated.HitPoints, updated.Inventory, updated.Facts, updated.EncounterState
            }, JsonOptions));
            if (await journal.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("The campaign update is already journaled; recover this action using Java before migration.");
        }
        await using (var complete = new NpgsqlCommand("""
            UPDATE campaign_action SET status = 'COMPLETED', updated_at = now() WHERE id = @action AND status = 'PROCESSING';
            UPDATE campaign_post SET status = 'COMPLETED', response = @response, updated_at = now()
                WHERE action_id = @action AND status = 'PROCESSING';
            """, connection, transaction))
        {
            complete.Parameters.AddWithValue("action", actionId);
            complete.Parameters.AddWithValue("response", response);
            if (await complete.ExecuteNonQueryAsync(cancellationToken) != 2)
                throw new InvalidOperationException("The action and post could not be completed together.");
        }
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Atomically applies a player correction and records its audit trail.</summary>
    public async Task CompleteCorrectionAsync(Guid actionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid campaign;
        Dictionary<string, string> payload;
        await using (var select = new NpgsqlCommand("""
            SELECT campaign_id, payload FROM campaign_action
            WHERE id = @id AND status = 'PROCESSING' AND kind = 'CORRECTION' FOR UPDATE
            """, connection, transaction))
        {
            select.Parameters.AddWithValue("id", actionId);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(1))
                throw new InvalidOperationException("The correction action is not processing or has no payload.");
            campaign = reader.GetGuid(0);
            payload = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1), JsonOptions)
                ?? throw new InvalidOperationException("The correction payload is invalid.");
        }
        if (!payload.TryGetValue("field", out var field) || !payload.TryGetValue("value", out var value))
            throw new InvalidOperationException("The correction payload is incomplete.");
        var state = await ReadStateAsync(connection, transaction, campaign, cancellationToken);
        var newValue = CorrectionValue(field, value, state);
        string oldValue;
        string response;
        string sql;
        object newData;
        switch (field)
        {
            case "hitPoints":
                oldValue = state.HitPoints.ToString(System.Globalization.CultureInfo.InvariantCulture);
                newData = int.Parse(newValue, System.Globalization.CultureInfo.InvariantCulture);
                sql = "UPDATE character_sheet SET hit_points = @value, updated_at = now() WHERE campaign_id = @campaign";
                response = $"Character hit points corrected from {oldValue} to {newValue}.";
                break;
            case "inventory":
                oldValue = JsonSerializer.Serialize(state.Inventory, JsonOptions);
                newData = newValue;
                sql = "UPDATE character_sheet SET inventory = @value, updated_at = now() WHERE campaign_id = @campaign";
                response = "Character inventory corrected.";
                break;
            case "encounterState":
                oldValue = state.EncounterState;
                newData = newValue;
                sql = "UPDATE campaign SET encounter_state = @value WHERE id = @campaign";
                response = $"Encounter state corrected to {newValue}.";
                break;
            default:
                throw new InvalidOperationException("The correction field is invalid.");
        }
        await using (var update = new NpgsqlCommand(sql, connection, transaction))
        {
            update.Parameters.AddWithValue("value", newData);
            update.Parameters.AddWithValue("campaign", campaign);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("The corrected campaign state could not be updated.");
        }
        await using (var audit = new NpgsqlCommand("""
            INSERT INTO character_correction (id, action_id, campaign_id, field_name, old_value, new_value)
            VALUES (@id, @action, @campaign, @field, @old, @new);
            INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
            VALUES (@action, 'campaign-update', 'PLAYER_CORRECTION', @request, @result);
            UPDATE campaign_action SET status = 'COMPLETED', updated_at = now() WHERE id = @action AND status = 'PROCESSING';
            UPDATE campaign_post SET status = 'COMPLETED', response = @response, updated_at = now()
                WHERE action_id = @action AND status = 'PROCESSING';
            """, connection, transaction))
        {
            audit.Parameters.AddWithValue("id", Guid.NewGuid());
            audit.Parameters.AddWithValue("action", actionId);
            audit.Parameters.AddWithValue("campaign", campaign);
            audit.Parameters.AddWithValue("field", field);
            audit.Parameters.AddWithValue("old", oldValue);
            audit.Parameters.AddWithValue("new", newValue);
            audit.Parameters.AddWithValue("request", JsonSerializer.Serialize(payload, JsonOptions));
            audit.Parameters.AddWithValue("result", JsonSerializer.Serialize(new { field, oldValue, newValue }, JsonOptions));
            audit.Parameters.AddWithValue("response", response);
            if (await audit.ExecuteNonQueryAsync(cancellationToken) != 4)
                throw new InvalidOperationException("The correction could not be completed and audited.");
        }
        await transaction.CommitAsync(cancellationToken);
    }

    internal static string CorrectionValue(string field, string value, GameState state)
    {
        switch (field)
        {
            case "hitPoints":
                if (!int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out var hp) || hp < 0 || hp > state.MaxHitPoints)
                    throw new ArgumentException("Hit points must be between zero and the character's maximum.");
                return hp.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case "inventory":
                var items = value.Split(',').Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
                if (items.Length > 50 || items.Any(item => item.Length > 100 || item.Contains('\n') || item.Contains('\r')))
                    throw new ArgumentException("Inventory can contain at most 50 valid items.");
                return JsonSerializer.Serialize(items, JsonOptions);
            case "encounterState":
                if (value is not ("NOT_STARTED" or "IN_PROGRESS" or "COMPLETED"))
                    throw new ArgumentException("Encounter state must be NOT_STARTED, IN_PROGRESS, or COMPLETED.");
                return value;
            default:
                throw new ArgumentException("That campaign field cannot be corrected here.");
        }
    }

    private static async Task<GameState> ReadStateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid campaign, CancellationToken cancellationToken)
    {
        await using var select = new NpgsqlCommand("""
            SELECT s.hit_points, s.max_hit_points, s.inventory, c.facts, c.encounter_state
            FROM campaign c JOIN character_sheet s ON s.campaign_id = c.id
            WHERE c.id = @campaign FOR UPDATE OF c, s
            """, connection, transaction);
        select.Parameters.AddWithValue("campaign", campaign);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Campaign state is missing.");
        var inventory = JsonSerializer.Deserialize<List<string>>(reader.GetString(2), JsonOptions)
            ?? throw new InvalidOperationException("Character inventory is invalid.");
        var facts = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3), JsonOptions)
            ?? throw new InvalidOperationException("Campaign facts are invalid.");
        return new GameState(reader.GetInt32(0), reader.GetInt32(1), inventory, facts, reader.GetString(4));
    }

    private static void ValidateSubmission(string key, string content)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            throw new ArgumentException("An idempotency key must contain between 1 and 100 characters.", nameof(key));
        if (string.IsNullOrWhiteSpace(content) || content.Length > 4000)
            throw new ArgumentException("Actions must contain between 1 and 4000 characters.", nameof(content));
    }

    private static async Task<Guid> LockCampaignAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT id FROM campaign WHERE campaign_slot = 1 FOR UPDATE", connection, transaction);
        return await command.ExecuteScalarAsync(ct) is Guid id
            ? id : throw new InvalidOperationException("A campaign has not been created.");
    }
}
