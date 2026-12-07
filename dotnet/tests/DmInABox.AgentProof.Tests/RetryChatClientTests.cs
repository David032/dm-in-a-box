using System.Net;
using System.Runtime.CompilerServices;
using DmInABox.Web;
using Microsoft.Extensions.AI;

namespace DmInABox.AgentProof.Tests;

public class RetryChatClientTests
{
    [Fact]
    public async Task RetriesOneTransientRequestWithTheSameMessages()
    {
        using var inner = new FailingClient(new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable));
        using var client = new RetryChatClient(inner);
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "private action")]);
        Assert.Equal("Done.", response.Text);
        Assert.Equal(2, inner.Calls);
        Assert.Equal(["private action", "private action"], inner.Inputs);
        using var stubbornInner = new FailingClient(new HttpRequestException("unavailable"), 2);
        using var stubborn = new RetryChatClient(stubbornInner);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            stubborn.GetResponseAsync([new ChatMessage(ChatRole.User, "action")]));
        Assert.Equal(2, stubbornInner.Calls);
    }

    [Fact]
    public async Task DoesNotRetryPermanentErrorsOrCallerCancellation()
    {
        using var inner = new FailingClient(new HttpRequestException("missing", null, HttpStatusCode.NotFound));
        using var client = new RetryChatClient(inner);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "action")]));
        Assert.Equal(1, inner.Calls);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var otherInner = new FailingClient(new TaskCanceledException());
        using var other = new RetryChatClient(otherInner);
        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            other.GetResponseAsync([new ChatMessage(ChatRole.User, "action")], cancellationToken: cancelled.Token));
        Assert.Equal(1, otherInner.Calls);
    }

    private sealed class FailingClient(Exception failure, int failures = 1) : IChatClient
    {
        public int Calls { get; private set; }
        public List<string> Inputs { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Inputs.Add(string.Join("", messages.Select(message => message.Text)));
            if (Calls <= failures)
                throw failure;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done.")));
        }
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
