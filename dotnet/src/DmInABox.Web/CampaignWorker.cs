using DmInABox.Foundation;
using DmInABox.AgentProof;
using Microsoft.Extensions.Hosting;
using System.Net;
using DungeonMasterService = DmInABox.DungeonMaster.DungeonMaster;

namespace DmInABox.Web;

/// <summary>Processes the single campaign's durable queue sequentially.</summary>
public sealed class CampaignWorker(ActionQueue queue, DungeonMasterService dungeonMaster,
    ILogger<CampaignWorker> logger, TimeSpan pollDelay) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await queue.RecoverInterruptedAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var action = await queue.ClaimNextAsync(stoppingToken);
            if (action is not null)
            {
                try
                {
                    if (action.Kind == "CORRECTION")
                        await queue.CompleteCorrectionAsync(action.Id, stoppingToken);
                    else if (action.Kind == "PLAYER")
                    {
                        var resolution = await dungeonMaster.ResolveAsync(action, stoppingToken);
                        await queue.CompletePlayerActionAsync(action.Id, resolution.Response, resolution.Effects, stoppingToken);
                    }
                    else
                        throw new InvalidOperationException("The action kind is unsupported.");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError("Campaign action {ActionId} failed during processing ({FailureType}).",
                        action.Id, exception.GetType().Name);
                    await queue.FailAsync(action.Id, FailureMessage(exception), stoppingToken);
                }
            }
            await Task.Delay(pollDelay, stoppingToken);
        }
    }

    internal static string FailureMessage(Exception failure)
    {
        for (Exception? cause = failure; cause is not null; cause = cause.InnerException)
        {
            if (cause is IncompatibleReplayException)
                return "This action cannot be safely replayed. Stop .NET, restore the verified pre-upgrade backup and recover the action using Java before upgrading again.";
            if (cause is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
                return "Ollama returned 404. Check OLLAMA_BASE_URL; the configured model may not be available in Ollama. Pull it (docker compose up ollama-pull, or ollama pull <OLLAMA_MODEL>), then retry.";
            var message = cause.Message;
            if (message.Contains("model", StringComparison.OrdinalIgnoreCase) &&
                (message.Contains("not found", StringComparison.Ordinal) || message.Contains("404", StringComparison.Ordinal)))
                return "The configured language model is not available in Ollama. Pull it (docker compose up ollama-pull, or ollama pull <OLLAMA_MODEL>), then retry.";
        }
        return "The DM could not complete this action. Check the local application logs, then retry.";
    }
}
