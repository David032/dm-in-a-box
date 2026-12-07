using DmInABox.Web;
using DmInABox.AgentProof;
using Npgsql;
using Microsoft.Extensions.AI;
using OllamaSharp;
using System.Net;

namespace DmInABox.AgentProof.Tests;

public class WebFoundationTests
{
    [Fact]
    public async Task MissingModelHttpFailureProvidesPullGuidance()
    {
        using var http = new HttpClient(new MissingModelHandler()) { BaseAddress = new Uri("http://localhost:11434") };
        using IChatClient client = new OllamaApiClient(http, "missing");
        var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello")]));
        Assert.Equal(HttpStatusCode.NotFound, Assert.IsType<HttpRequestException>(exception).StatusCode);
        var message = CampaignWorker.FailureMessage(exception);
        Assert.Contains("model may not be available in Ollama", message);
        Assert.Contains("ollama pull", message);
    }

    private sealed class MissingModelHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("""{"error":"model 'missing' not found"}""")
            });
    }

    [Fact]
    public void IncompatibleReplayProvidesSafeRecoveryInstructionsWithoutExceptionDetails()
    {
        var message = CampaignWorker.FailureMessage(new IncompatibleReplayException("private campaign text"));
        Assert.Contains("Stop .NET", message);
        Assert.Contains("backup", message);
        Assert.Contains("Java", message);
        Assert.DoesNotContain("private campaign text", message);
    }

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
        Assert.Throws<InvalidOperationException>(() => WebSettings.DatabaseConnectionString(
            "jdbc:postgresql://db/campaign?sslmode=verify-full&sslmode=disable", null, null));
        Assert.Throws<InvalidOperationException>(() => WebSettings.DatabaseConnectionString(
            "jdbc:postgresql://db/campaign?sslmode=unknown", null, null));
        Assert.Throws<InvalidOperationException>(() => WebSettings.DatabaseConnectionString(
            "jdbc:postgresql://db/campaign?connectTimeout=10", null, null));
    }

    [Theory]
    [InlineData("disable", SslMode.Disable)]
    [InlineData("allow", SslMode.Allow)]
    [InlineData("prefer", SslMode.Prefer)]
    [InlineData("require", SslMode.Require)]
    [InlineData("verify-ca", SslMode.VerifyCA)]
    [InlineData("verify-full", SslMode.VerifyFull)]
    public void PreservesJdbcSslMode(string jdbcMode, SslMode expected)
    {
        var connection = WebSettings.DatabaseConnectionString(
            $"jdbc:postgresql://db/campaign?sslmode={jdbcMode}", null, null);
        Assert.Equal(expected, new NpgsqlConnectionStringBuilder(connection).SslMode);
    }

    [Fact]
    public void ValidatesListeningPort()
    {
        Assert.Equal(8080, WebSettings.ReadPort(null));
        Assert.Equal(1234, WebSettings.ReadPort("1234"));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadPort("0"));
    }

    [Fact]
    public void ValidatesWorkerAndTimeoutSettings()
    {
        Assert.False(WebSettings.ReadBoolean(null, false));
        Assert.True(WebSettings.ReadBoolean("true", false));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadBoolean("maybe", false));
        Assert.Equal(TimeSpan.FromMilliseconds(1500), WebSettings.ReadPollDelay(null));
        Assert.Equal(TimeSpan.FromSeconds(5), WebSettings.ReadTimeout("5s", TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMinutes(5), WebSettings.ReadTimeout("5m", TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMilliseconds(500), WebSettings.ReadTimeout("500ms", TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMilliseconds(25), WebSettings.ReadTimeout("25", TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromHours(2), WebSettings.ReadTimeout("2h", TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMinutes(5), WebSettings.ReadTimeout("PT5M", TimeSpan.Zero));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadTimeout("0s", TimeSpan.Zero));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadTimeout("30d", TimeSpan.Zero));
        Assert.Throws<InvalidOperationException>(() => WebSettings.ReadTimeout("nonsense", TimeSpan.Zero));
    }
}
