using DmInABox.Web;
using Npgsql;

namespace DmInABox.AgentProof.Tests;

public class WebFoundationTests
{
    [Theory]
    [InlineData(null, "1234567890123456")]
    [InlineData(" ", "1234567890123456")]
    [InlineData("player", "short")]
    public void RefusesInvalidConfiguredCredentials(string? username, string password)
    {
        Assert.Throws<InvalidOperationException>(() => new AccountCredentials(username, password));
    }

    [Fact]
    public void AcceptsOnlyConfiguredCredentials()
    {
        var credentials = new AccountCredentials("player", "a long secret passphrase");
        Assert.True(credentials.Matches("player", "a long secret passphrase"));
        Assert.False(credentials.Matches("other", "a long secret passphrase"));
        Assert.False(credentials.Matches("player", "wrong"));
    }

    [Fact]
    public void ConvertsConfiguredJdbcSettingsWithoutLeakingOrIgnoringOptions()
    {
        var value = WebSettings.DatabaseConnectionString("jdbc:postgresql://db:6543/campaign", "player", "a;b");
        var settings = new NpgsqlConnectionStringBuilder(value);
        Assert.Equal("db", settings.Host);
        Assert.Equal(6543, settings.Port);
        Assert.Equal("campaign", settings.Database);
        Assert.Equal("player", settings.Username);
        Assert.Equal("a;b", settings.Password);
        Assert.Throws<InvalidOperationException>(() =>
            WebSettings.DatabaseConnectionString("jdbc:postgresql://db/campaign?sslmode=disable", null, null));
    }

    [Fact]
    public void ValidatesListeningPort()
    {
        Assert.Equal(8080, WebSettings.ReadPort(null));
        Assert.Equal(1234, WebSettings.ReadPort("1234"));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadPort("0"));
    }
}
