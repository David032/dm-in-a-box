using DmInABox.AgentProof;
using DmInABox.Foundation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DmInABox.Web.Pages;

/// <summary>Shows the private forum and accepts ordered campaign actions.</summary>
public sealed class IndexModel(CampaignStore campaigns, ActionQueue queue, CampaignTools rules, IConfiguration configuration) : PageModel
{
    /// <summary>Gets the campaign snapshot shown on this page.</summary>
    public CampaignView Campaign { get; private set; } = null!;
    /// <summary>Gets whether the experimental campaign worker is enabled.</summary>
    public bool WorkerEnabled => WebSettings.ReadBoolean(configuration["CAMPAIGN_WORKER_ENABLED"], false);
    /// <summary>Gets the optional local rules query.</summary>
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    /// <summary>Gets the matching local rules passages.</summary>
    public IReadOnlyList<RuleHit> RuleHits { get; private set; } = [];
    /// <summary>Gets or sets the submitted action key.</summary>
    [BindProperty] public string? IdempotencyKey { get; set; }
    /// <summary>Gets or sets the player action.</summary>
    [BindProperty] public string? PlayerContent { get; set; }
    /// <summary>Gets or sets the requested correction field.</summary>
    [BindProperty] public string? Field { get; set; }
    /// <summary>Gets or sets the requested correction value.</summary>
    [BindProperty] public string? Value { get; set; }
    /// <summary>Gets or sets the player's reason for a correction.</summary>
    [BindProperty] public string? Reason { get; set; }
    /// <summary>Gets or sets the selected action identifier.</summary>
    [BindProperty] public Guid ActionId { get; set; }
    /// <summary>Gets or sets a safe validation error after redirect.</summary>
    [TempData] public string? Error { get; set; }

    /// <summary>Loads the campaign and optional local rules results.</summary>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var campaign = await campaigns.ReadAsync(cancellationToken);
        if (campaign is null)
            return RedirectToPage("/Setup");
        Campaign = campaign;
        if (Q?.Length > 300)
            Error = "Rules searches must contain at most 300 characters.";
        else
            RuleHits = rules.Search(Q, 8);
        return Page();
    }

    /// <summary>Queues an idempotent player action.</summary>
    public async Task<IActionResult> OnPostActionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await queue.SubmitPlayerActionAsync(IdempotencyKey!, PlayerContent!, cancellationToken);
        }
        catch (ArgumentException)
        {
            Error = "Actions must contain between 1 and 4000 characters and a valid submission key.";
        }
        return RedirectToPage();
    }

    /// <summary>Queues an auditable player correction.</summary>
    public async Task<IActionResult> OnPostCorrectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await queue.SubmitCorrectionAsync(IdempotencyKey!, Field!, Value!, Reason!, cancellationToken);
        }
        catch (ArgumentException exception)
        {
            Error = exception.Message;
        }
        return RedirectToPage();
    }

    /// <summary>Retries a failed action while retaining its journal.</summary>
    public async Task<IActionResult> OnPostRetryAsync(CancellationToken cancellationToken)
    {
        try
        {
            await queue.RetryAsync(ActionId, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            Error = "The action cannot be retried.";
        }
        return RedirectToPage();
    }

    /// <summary>Signs out the current player.</summary>
    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToPage("/Login");
    }
}
