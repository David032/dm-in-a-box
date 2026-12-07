using Npgsql;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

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

    /// <summary>Parses a positive Spring-style or ISO-8601 HTTP timeout.</summary>
    public static TimeSpan ReadTimeout(string? value, TimeSpan defaultValue)
    {
        if (value is null)
            return defaultValue;
        var text = value.Trim();
        var match = Regex.Match(text, @"\A(?<count>\+?[0-9]+)(?<unit>ms|s|m|h|d)?\z",
            RegexOptions.CultureInvariant);
        TimeSpan timeout;
        if (match.Success && long.TryParse(match.Groups["count"].Value, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var count))
        {
            long unit = match.Groups["unit"].Value switch
            {
                "" or "ms" => 1,
                "s" => 1000,
                "m" => 60_000,
                "h" => 3_600_000,
                "d" => 86_400_000,
                _ => 0
            };
            if (count < 1 || unit == 0 || count > int.MaxValue / unit)
                throw new InvalidOperationException("Ollama timeout must be between 1 ms and 2147483647 ms.");
            timeout = TimeSpan.FromMilliseconds(count * unit);
        }
        else
        {
            try
            {
                timeout = XmlConvert.ToTimeSpan(text);
            }
            catch (Exception exception) when (exception is FormatException or OverflowException)
            {
                throw new InvalidOperationException("Ollama timeout must be a positive duration such as 500ms, 5s, 5m or PT5M.", exception);
            }
        }
        if (timeout < TimeSpan.FromMilliseconds(1) || timeout > TimeSpan.FromMilliseconds(int.MaxValue))
            throw new InvalidOperationException("Ollama timeout must be between 1 ms and 2147483647 ms.");
        return timeout;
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
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("DATABASE_URL must be a PostgreSQL JDBC URL without embedded credentials or a fragment.");
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
            Username = username ?? "campaign",
            Password = password ?? ""
        };
        if (!string.IsNullOrEmpty(uri.Query))
        {
            var parameters = uri.Query[1..].Split('&');
            if (parameters.Length != 1)
                throw new InvalidOperationException("DATABASE_URL supports only one sslmode parameter; other or duplicate parameters are unsupported.");
            var parts = parameters[0].Split('=', 2);
            if (parts.Length != 2 || Uri.UnescapeDataString(parts[0]) != "sslmode")
                throw new InvalidOperationException("DATABASE_URL supports only the sslmode JDBC parameter.");
            builder.SslMode = Uri.UnescapeDataString(parts[1]) switch
            {
                "disable" => SslMode.Disable,
                "allow" => SslMode.Allow,
                "prefer" => SslMode.Prefer,
                "require" => SslMode.Require,
                "verify-ca" => SslMode.VerifyCA,
                "verify-full" => SslMode.VerifyFull,
                _ => throw new InvalidOperationException("DATABASE_URL has an unsupported sslmode value.")
            };
        }
        return builder.ConnectionString;
    }
}
