using Npgsql;

namespace DmInABox.Web;

/// <summary>Converts the Java deployment settings for the .NET host.</summary>
public static class WebSettings
{
    /// <summary>Validates the configured local HTTP port.</summary>
    public static int ReadPort(string? value)
    {
        if (value is null)
            return 8080;
        if (!int.TryParse(value, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("PORT must be between 1 and 65535.");
        return port;
    }

    /// <summary>Converts a JDBC PostgreSQL URL and separate credentials into an Npgsql connection string.</summary>
    public static string DatabaseConnectionString(string? jdbcUrl, string? username, string? password)
    {
        jdbcUrl ??= "jdbc:postgresql://localhost:5432/campaign";
        const string prefix = "jdbc:";
        if (!jdbcUrl.StartsWith(prefix, StringComparison.Ordinal) ||
            !Uri.TryCreate(jdbcUrl[prefix.Length..], UriKind.Absolute, out var uri) ||
            uri.Scheme != "postgresql" || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.AbsolutePath.Length < 2 || uri.AbsolutePath[1..].Contains('/') ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("DATABASE_URL must be a PostgreSQL JDBC URL without parameters or embedded credentials.");
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
            Username = username ?? "campaign",
            Password = password ?? ""
        };
        return builder.ConnectionString;
    }
}
