using System.Text.Json;
using Npgsql;

namespace DmInABox.AgentProof;

/// <summary>Reads and commits model decisions and tool results in the existing journal tables.</summary>
/// <remarks>This proof does not initialise or migrate a database.</remarks>
public sealed class PostgresJournal(NpgsqlDataSource dataSource) : IDurableJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public async Task EnsureReplaySafeAsync(Guid actionId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT EXISTS (
                SELECT 1 FROM action_journal j
                WHERE j.action_id = @action AND (
                    (j.tool_key LIKE 'tool:%' AND NOT EXISTS (
                        SELECT 1 FROM action_model_step s
                        WHERE s.action_id = j.action_id AND s.step::text = split_part(j.tool_key, ':', 2)
                    ))
                    OR (j.tool_type = 'DICE_ROLL' AND j.tool_key LIKE 'roll:%' AND NOT EXISTS (
                        SELECT 1 FROM action_model_step s WHERE s.action_id = j.action_id AND s.step = 0
                    ))
                )
            )
            """);
        command.Parameters.AddWithValue("action", actionId);
        if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
            throw new IncompatibleReplayException("An unfinished legacy action requires recovery using Java before migration.");
    }

    /// <inheritdoc />
    public async Task<ModelStep?> FindStepAsync(Guid actionId, int round, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT response FROM action_model_step WHERE action_id = @action AND step = @step");
        command.Parameters.AddWithValue("action", actionId);
        command.Parameters.AddWithValue("step", round);
        var value = (string?)await command.ExecuteScalarAsync(cancellationToken);
        if (value is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<ModelStep>(value, JsonOptions)
                ?? throw new IncompatibleReplayException("The saved model step is empty; recover the action using Java.");
        }
        catch (JsonException exception)
        {
            throw new IncompatibleReplayException("The saved model step is incompatible; recover the action using Java.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<ModelStep> RecordStepAsync(Guid actionId, int round, ModelStep step, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO action_model_step (action_id, step, response)
            VALUES (@action, @step, @response)
            ON CONFLICT (action_id, step) DO NOTHING
            """);
        command.Parameters.AddWithValue("action", actionId);
        command.Parameters.AddWithValue("step", round);
        command.Parameters.AddWithValue("response", JsonSerializer.Serialize(step, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return await FindStepAsync(actionId, round, cancellationToken)
            ?? throw new InvalidOperationException("The model step was not persisted.");
    }

    /// <inheritdoc />
    public async Task<string?> FindResultAsync(Guid actionId, string key, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT result FROM action_journal WHERE action_id = @action AND tool_key = @key");
        command.Parameters.AddWithValue("action", actionId);
        command.Parameters.AddWithValue("key", key);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<string> RecordResultAsync(Guid actionId, string key, string type, string request, string result,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO action_journal (action_id, tool_key, tool_type, request, result)
            VALUES (@action, @key, @type, @request, @result)
            ON CONFLICT (action_id, tool_key) DO NOTHING
            """);
        command.Parameters.AddWithValue("action", actionId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("request", request);
        command.Parameters.AddWithValue("result", result);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return await FindResultAsync(actionId, key, cancellationToken)
            ?? throw new InvalidOperationException("The tool result was not persisted.");
    }
}
