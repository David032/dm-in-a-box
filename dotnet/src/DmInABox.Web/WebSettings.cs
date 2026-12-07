using Npgsql;

namespace DmInABox.Web;

/// <summary>Converts the Java deployment settings for the .NET host.</summary>
public static class WebSettings
{
    /// <summary>Reads the worker polling delay in milliseconds.</summary>
    public static TimeSpan ReadPollDelay(string? value)
    {
        if (value is null)
            return TimeSpan.FromMilliseconds(1500);
        if (!int.TryParse(value, out var milliseconds) || milliseconds < 1)
            throw new InvalidOperationException("CAMPAIGN_WORKER_POLL_DELAY must be a positive number of milliseconds.");
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    /// <summary>Reads a strict boolean setting, using the given default when absent.</summary>
    public static bool ReadBoolean(string? value, bool defaultValue)
    {
        if (value is null)
            return defaultValue;
        return bool.TryParse(value, out var result) ? result :
            throw new InvalidOperationException("Boolean settings must be true or false.");
    }

    /// <summary>Parses the configured HTTP timeout in seconds or minutes.</summary>
    public static TimeSpan ReadTimeout(string? value, TimeSpan defaultValue)
    {
        if (value is null)
            return defaultValue;
        var unit = value.EndsWith('s') ? TimeSpan.FromSeconds(1) :
            value.EndsWith('m') ? TimeSpan.FromMinutes(1) : TimeSpan.Zero;
        if (unit == TimeSpan.Zero || !int.TryParse(value[..^1], out var count) || count < 1 ||
            (long)unit.TotalMilliseconds * count > int.MaxValue)
            throw new InvalidOperationException("Ollama timeout must be a positive number followed by s or m.");
        return unit * count;
    }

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
