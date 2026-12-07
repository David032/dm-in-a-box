using DmInABox.Foundation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DmInABox.Web.Pages;

/// <summary>Returns the authenticated campaign snapshot used for status polling.</summary>
public sealed class StatusModel(CampaignStore campaigns) : PageModel
{
    /// <summary>Returns the current snapshot or a not-found response before setup.</summary>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var campaign = await campaigns.ReadAsync(cancellationToken);
        return campaign is null ? NotFound() : new JsonResult(campaign);
    }
}
