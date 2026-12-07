using DmInABox.Foundation;
using DmInABox.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Npgsql;

/// <summary>Starts the experimental, single-user .NET application.</summary>
public static class Program
{
    /// <summary>Configures authentication, schema checks and Razor Pages.</summary>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
            builder.WebHost.UseUrls($"http://127.0.0.1:{WebSettings.ReadPort(builder.Configuration["PORT"])}");
        var credentials = new AccountCredentials(
            builder.Configuration["APP_USERNAME"] ?? "player", builder.Configuration["APP_PASSWORD"]);
        var connectionString = WebSettings.DatabaseConnectionString(
            builder.Configuration["DATABASE_URL"], builder.Configuration["DATABASE_USER"],
            builder.Configuration["DATABASE_PASSWORD"]);
        builder.Services.AddSingleton(credentials);
        builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.LoginPath = "/Login";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.SlidingExpiration = false;
        });
        builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(
            new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        builder.Services.AddRazorPages(options => options.Conventions.AllowAnonymousToPage("/Login"));
        var app = builder.Build();
        await new SchemaMigrator(app.Services.GetRequiredService<NpgsqlDataSource>()).MigrateAsync();
        app.UseExceptionHandler("/Error");
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages();
        await app.RunAsync();
    }
}
