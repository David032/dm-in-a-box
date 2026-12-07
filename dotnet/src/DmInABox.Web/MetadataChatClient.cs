using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace DmInABox.Web;

/// <summary>Optionally logs model request duration and failure class without message content.</summary>
public sealed class MetadataChatClient(IChatClient innerClient, ILogger<MetadataChatClient> logger) : DelegatingChatClient(innerClient)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            logger.LogInformation("DM model request completed in {DurationMilliseconds} ms.", timer.ElapsedMilliseconds);
            return response;
        }
        catch (Exception exception)
        {
            logger.LogWarning("DM model request failed after {DurationMilliseconds} ms ({FailureType}).",
                timer.ElapsedMilliseconds, exception.GetType().Name);
            throw;
        }
    }
}
