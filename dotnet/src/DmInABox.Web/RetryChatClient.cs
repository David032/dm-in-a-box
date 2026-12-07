using System.Net;
using Microsoft.Extensions.AI;

namespace DmInABox.Web;

/// <summary>Retries one transient model request without invoking any tools.</summary>
public sealed class RetryChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var request = messages.ToArray();
        try
        {
            return await base.GetResponseAsync(request, options, cancellationToken);
        }
        catch (HttpRequestException exception) when (IsTransient(exception) && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        return await base.GetResponseAsync(request, options, cancellationToken);
    }

    private static bool IsTransient(HttpRequestException exception) =>
        exception.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
        (int?)exception.StatusCode >= 500;
}
