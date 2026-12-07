using System.Text;
using Npgsql;

namespace DmInABox.Foundation;

/// <summary>Describes how the baseline schema was recognised or created.</summary>
public enum SchemaOrigin
{
    /// <summary>A new database was created using the baseline SQL migrations.</summary>
    Created,
    /// <summary>An existing database has matching .NET migration history.</summary>
    DotNet,
    /// <summary>An existing Java database has matching Flyway migration history.</summary>
    Flyway
}

/// <summary>Applies the baseline schema or recognises an unchanged Java-managed schema.</summary>
/// <remarks>Stop Java and all other workers before running migrations. Unknown histories fail closed.</remarks>
public sealed class SchemaMigrator(NpgsqlDataSource dataSource)
{
    private static readonly Migration[] Migrations =
    [
        Load(1, "V1__create_campaign_tables.sql"),
        Load(2, "V2__model_steps.sql")
    ];

    /// <summary>Checks and, for an empty database only, creates the schema in one transaction.</summary>
    public async Task<SchemaOrigin> MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock(564225443662)", cancellationToken);
        await ExecuteAsync(connection, transaction, "SET LOCAL search_path TO public, pg_catalog", cancellationToken);
        var flyway = await ExistsAsync(connection, transaction, "public.flyway_schema_history", cancellationToken);
        var dotnet = await ExistsAsync(connection, transaction, "public.dm_schema_history", cancellationToken);
        if (flyway && dotnet)
            throw new InvalidOperationException("Multiple migration histories found; do not start the application.");
        SchemaOrigin origin;
        if (flyway)
        {
            await ValidateFlywayAsync(connection, transaction, cancellationToken);
            origin = SchemaOrigin.Flyway;
        }
        else if (dotnet)
        {
            await ValidateDotNetAsync(connection, transaction, cancellationToken);
            origin = SchemaOrigin.DotNet;
        }
        else
        {
            await using var tables = new NpgsqlCommand("""
                SELECT count(*) FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')
                """, connection, transaction);
            if ((long)(await tables.ExecuteScalarAsync(cancellationToken))! != 0)
                throw new InvalidOperationException("Database has objects but no recognised migration history; restore or inspect it before upgrading.");
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE dm_schema_history (
                    version INTEGER PRIMARY KEY,
                    script TEXT NOT NULL,
                    checksum INTEGER NOT NULL,
                    installed_on TIMESTAMPTZ NOT NULL DEFAULT now()
                )
                """, cancellationToken);
            foreach (var migration in Migrations)
            {
                await ExecuteAsync(connection, transaction, migration.Sql, cancellationToken);
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO dm_schema_history (version, script, checksum) VALUES (@version, @script, @checksum)
                    """, connection, transaction);
                insert.Parameters.AddWithValue("version", migration.Version);
                insert.Parameters.AddWithValue("script", migration.Script);
                insert.Parameters.AddWithValue("checksum", migration.Checksum);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            origin = SchemaOrigin.Created;
        }
        await ValidateTablesAsync(connection, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return origin;
    }

    private static async Task ValidateFlywayAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT version, script, checksum, success, type FROM flyway_schema_history ORDER BY installed_rank", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var found = new HashSet<int>();
        while (await reader.ReadAsync(ct))
        {
            if (!reader.GetBoolean(3))
                throw new InvalidOperationException("Flyway has a failed migration; repair it using Java before upgrading.");
            if (reader.IsDBNull(0))
            {
                if (reader.GetString(4) != "SCHEMA")
                    throw new InvalidOperationException("Flyway contains an unsupported migration.");
                continue;
            }
            if (!int.TryParse(reader.GetString(0), out var version) || reader.IsDBNull(2) ||
                reader.GetString(4) != "SQL" || !Matches(version, reader.GetString(1), reader.GetInt32(2)) || !found.Add(version))
                throw new InvalidOperationException("Flyway migration history is incompatible; recover or upgrade using Java first.");
        }
        if (found.Count != Migrations.Length)
            throw new InvalidOperationException("Flyway migrations are incomplete; start the Java application to finish them before upgrading.");
    }

    private static async Task ValidateDotNetAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT version, script, checksum FROM dm_schema_history ORDER BY version", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var count = 0;
        while (await reader.ReadAsync(ct))
        {
            if (!Matches(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2)))
                throw new InvalidOperationException(".NET migration history is incompatible.");
            count++;
        }
        if (count != Migrations.Length)
            throw new InvalidOperationException(".NET migration history is incomplete.");
    }

    private static bool Matches(int version, string script, int checksum) =>
        Migrations.Any(m => m.Version == version && m.Script == script && m.Checksum == checksum);

    private static async Task ValidateTablesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        foreach (var name in new[] { "campaign", "character_sheet", "campaign_action", "campaign_post",
                     "action_journal", "character_correction", "action_model_step" })
            if (!await ExistsAsync(connection, transaction, "public." + name, ct))
                throw new InvalidOperationException($"Required database table {name} is missing.");
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string name, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection, transaction);
        command.Parameters.AddWithValue("name", name);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static Migration Load(int version, string script)
    {
        using var stream = typeof(SchemaMigrator).Assembly.GetManifestResourceStream("DmInABox.Foundation." + script)
            ?? throw new InvalidOperationException($"Missing embedded migration {script}.");
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        var sql = reader.ReadToEnd();
        return new Migration(version, script, sql, FlywayChecksum(sql));
    }

    internal static int FlywayChecksum(string sql)
    {
        uint crc = uint.MaxValue;
        using var reader = new StringReader(sql.TrimStart('\uFEFF'));
        string? line;
        while ((line = reader.ReadLine()) is not null)
            foreach (var value in Encoding.UTF8.GetBytes(line))
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
            }
        return unchecked((int)~crc);
    }

    private sealed record Migration(int Version, string Script, string Sql, int Checksum);
}
