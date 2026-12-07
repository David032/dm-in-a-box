using System.ComponentModel.DataAnnotations;
using DmInABox.Foundation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

namespace DmInABox.Web.Pages;

/// <summary>Creates the single private campaign and starting character.</summary>
public sealed class SetupModel(CampaignStore campaigns) : PageModel
{
    /// <summary>Gets or sets the campaign title.</summary>
    [BindProperty, Required, StringLength(100)] public string CampaignName { get; set; } = "A New Adventure";
    /// <summary>Gets or sets the character name.</summary>
    [BindProperty, Required, StringLength(100)] public string CharacterName { get; set; } = "";
    /// <summary>Gets or sets the character species.</summary>
    [BindProperty, Required, StringLength(80)] public string Species { get; set; } = "";
    /// <summary>Gets or sets the character class.</summary>
    [BindProperty, Required, StringLength(80)] public string ClassName { get; set; } = "";
    /// <summary>Gets or sets starting and maximum hit points.</summary>
    [BindProperty, Range(1, 1000)] public int HitPoints { get; set; } = 10;

    /// <summary>Shows setup only until a campaign exists.</summary>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await campaigns.ReadAsync(cancellationToken) is null ? Page() : RedirectToPage("/Index");

    /// <summary>Validates and creates the initial campaign.</summary>
    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return Page();
        try
        {
            await campaigns.CreateAsync(CampaignName, CharacterName, Species, ClassName, HitPoints, cancellationToken);
            return RedirectToPage("/Index");
        }
        catch (ArgumentException)
        {
            ModelState.AddModelError(string.Empty, "Complete all setup fields within the displayed limits.");
            return Page();
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return RedirectToPage("/Index");
        }
    }
}
