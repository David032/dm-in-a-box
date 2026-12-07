using DmInABox.Foundation;
using Npgsql;

namespace DmInABox.AgentProof.Tests;

public class SchemaMigratorTests
{
    [Fact]
    [Trait("Category", "Migration")]
    public async Task CreatesFreshSchemaAndRecognisesItsHistory()
    {
        await using var database = CreateDataSource("proof_fresh");
        var migrator = new SchemaMigrator(database);
        Assert.Equal(SchemaOrigin.Created, await migrator.MigrateAsync());
        Assert.Equal(SchemaOrigin.DotNet, await migrator.MigrateAsync());
        await using var command = database.CreateCommand("SELECT count(*) FROM dm_schema_history");
        Assert.Equal(2L, await command.ExecuteScalarAsync());
    }

    [Fact]
    [Trait("Category", "Migration")]
    public async Task RecognisesJavaFlywayDatabaseWithoutChangingHistoryOrData()
    {
        await using var database = CreateDataSource("proof_java");
        var campaign = Guid.NewGuid();
        await using (var seed = database.CreateCommand("INSERT INTO campaign (id, name) VALUES (@id, 'Existing campaign')"))
        {
            seed.Parameters.AddWithValue("id", campaign);
            await seed.ExecuteNonQueryAsync();
        }
        Assert.Equal(SchemaOrigin.Flyway, await new SchemaMigrator(database).MigrateAsync());
        await using var command = database.CreateCommand("""
            SELECT (SELECT name FROM campaign WHERE id = @id),
                   (SELECT count(*) FROM flyway_schema_history),
                   to_regclass('public.dm_schema_history')
            """);
        command.Parameters.AddWithValue("id", campaign);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("Existing campaign", reader.GetString(0));
        Assert.Equal(2L, reader.GetInt64(1));
        Assert.True(reader.IsDBNull(2));
    }

    [Fact]
    [Trait("Category", "Migration")]
    public async Task RefusesUnmanagedDatabaseWithoutChangingIt()
    {
        await using var database = CreateDataSource("proof_unmanaged");
        await using (var command = database.CreateCommand("CREATE TABLE unrelated (id integer)"))
            await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaMigrator(database).MigrateAsync());
        await using var check = database.CreateCommand("SELECT to_regclass('public.unrelated'), to_regclass('public.dm_schema_history')");
        await using var reader = await check.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.False(reader.IsDBNull(0));
        Assert.True(reader.IsDBNull(1));
    }

    [Fact]
    [Trait("Category", "Migration")]
    public async Task RefusesFlywayChecksumMismatchWithoutChangingHistory()
    {
        await using var database = CreateDataSource("proof_bad_flyway");
        await using (var command = database.CreateCommand("""
            CREATE TABLE flyway_schema_history (
                installed_rank integer PRIMARY KEY, version varchar(50), script varchar(1000),
                checksum integer, success boolean NOT NULL, type varchar(20) NOT NULL
            );
            INSERT INTO flyway_schema_history VALUES (1, '1', 'V1__create_campaign_tables.sql', 1, true, 'SQL');
            """))
            await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaMigrator(database).MigrateAsync());
        await using var check = database.CreateCommand("SELECT count(*), max(checksum) FROM flyway_schema_history");
        await using var reader = await check.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt32(1));
    }

    private static NpgsqlDataSource CreateDataSource(string database)
    {
        if (Environment.GetEnvironmentVariable("CI") != "true")
            throw new InvalidOperationException("PostgreSQL integration tests must run only in CI.");
        var builder = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("PROOF_POSTGRES") ?? throw new InvalidOperationException("Missing PROOF_POSTGRES."))
        {
            Database = database
        };
        return NpgsqlDataSource.Create(builder.ConnectionString);
    }
}
