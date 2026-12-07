using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DmInABox.Web.Pages;

/// <summary>Signs in the configured player.</summary>
public sealed class LoginModel(AccountCredentials credentials) : PageModel
{
    /// <summary>Gets or sets the submitted username.</summary>
    [BindProperty] public string? Username { get; set; }
    /// <summary>Gets or sets the submitted password.</summary>
    [BindProperty] public string? Password { get; set; }
    /// <summary>Gets whether the submitted credentials were rejected.</summary>
    public bool InvalidCredentials { get; private set; }

    /// <summary>Checks credentials and issues an authentication cookie on success.</summary>
    public async Task<IActionResult> OnPostAsync()
    {
        if (!credentials.Matches(Username, Password))
        {
            InvalidCredentials = true;
            Password = null;
            ModelState.Remove(nameof(Password));
            return Page();
        }
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, Username!)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return RedirectToPage("/Index");
    }
}
