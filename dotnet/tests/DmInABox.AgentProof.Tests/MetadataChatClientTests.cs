using System.Runtime.CompilerServices;
using DmInABox.Web;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace DmInABox.AgentProof.Tests;

public class MetadataChatClientTests
{
    [Fact]
    public async Task LogsOnlyTimingAndFailureType()
    {
        var logger = new RecordingLogger();
        using var client = new MetadataChatClient(new FailingClient(), logger);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "private prompt")]));
        var message = Assert.Single(logger.Messages);
        Assert.Contains("InvalidOperationException", message);
        Assert.DoesNotContain("private", message);
        Assert.DoesNotContain("secret", message);
    }

    private sealed class RecordingLogger : ILogger<MetadataChatClient>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class FailingClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("secret response");
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            throw new NotSupportedException();
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
