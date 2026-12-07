using Npgsql;
using System.Text.Json;

namespace DmInABox.Foundation;

/// <summary>A claimed campaign action, retaining its original Java-compatible identifiers and payload.</summary>
public sealed record ClaimedAction(Guid Id, Guid CampaignId, long Sequence, string Kind, string Input, string? Payload);

/// <summary>Persists and claims ordered campaign actions for a single application worker.</summary>
/// <remarks>This queue does not start a worker or process corrections.</remarks>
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
        await using (var existing = new NpgsqlCommand(
            "SELECT id FROM campaign_action WHERE campaign_id = @campaign AND idempotency_key = @key", connection, transaction))
        {
            existing.Parameters.AddWithValue("campaign", campaign);
            existing.Parameters.AddWithValue("key", idempotencyKey);
            if (await existing.ExecuteScalarAsync(cancellationToken) is Guid id)
            {
                await transaction.CommitAsync(cancellationToken);
                return id;
            }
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
            INSERT INTO campaign_action (id, campaign_id, sequence, idempotency_key, kind, input, status)
            VALUES (@action, @campaign, @sequence, @key, 'PLAYER', @content, 'PENDING');
            INSERT INTO campaign_post (id, action_id, campaign_id, sequence, author, content, status)
            VALUES (@post, @action, @campaign, @sequence, 'PLAYER', @content, 'PENDING');
            """, connection, transaction);
        insert.Parameters.AddWithValue("action", action);
        insert.Parameters.AddWithValue("campaign", campaign);
        insert.Parameters.AddWithValue("sequence", sequence);
        insert.Parameters.AddWithValue("key", idempotencyKey);
        insert.Parameters.AddWithValue("content", content.Trim());
        insert.Parameters.AddWithValue("post", Guid.NewGuid());
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
        GameState original;
        await using (var select = new NpgsqlCommand("""
            SELECT s.hit_points, s.max_hit_points, s.inventory, c.facts, c.encounter_state
            FROM campaign c JOIN character_sheet s ON s.campaign_id = c.id
            WHERE c.id = @campaign FOR UPDATE OF c, s
            """, connection, transaction))
        {
            select.Parameters.AddWithValue("campaign", campaign);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Campaign state is missing.");
            var inventory = JsonSerializer.Deserialize<List<string>>(reader.GetString(2), JsonOptions)
                ?? throw new InvalidOperationException("Character inventory is invalid.");
            var facts = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(3), JsonOptions)
                ?? throw new InvalidOperationException("Campaign facts are invalid.");
            original = new GameState(reader.GetInt32(0), reader.GetInt32(1), inventory, facts, reader.GetString(4));
        }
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
