using DmInABox.Foundation;
using DmInABox.AgentProof;
using DmInABox.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.AI;
using Npgsql;
using OllamaSharp;
using DungeonMasterService = DmInABox.DungeonMaster.DungeonMaster;

/// <summary>Starts the experimental, single-user .NET application.</summary>
public static class Program
{
    /// <summary>Configures authentication, schema checks and Razor Pages.</summary>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
            builder.WebHost.UseUrls($"http://127.0.0.1:{WebSettings.ReadPort(builder.Configuration["PORT"])}");
        var credentials = new AccountCredentials(
            builder.Configuration["APP_USERNAME"] ?? "player", builder.Configuration["APP_PASSWORD"]);
        var connectionString = WebSettings.DatabaseConnectionString(
            builder.Configuration["DATABASE_URL"], builder.Configuration["DATABASE_USER"],
            builder.Configuration["DATABASE_PASSWORD"]);
        builder.Services.AddSingleton(credentials);
        builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
        builder.Services.AddSingleton(new CampaignTools(Path.Combine(AppContext.BaseDirectory, "srd")));
        builder.Services.AddSingleton<ActionQueue>();
        builder.Services.AddSingleton<CampaignStore>();
        if (WebSettings.ReadBoolean(builder.Configuration["CAMPAIGN_WORKER_ENABLED"], false))
        {
            var endpointText = builder.Configuration["OLLAMA_BASE_URL"] ?? "http://localhost:11434";
            if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) ||
                endpoint.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(endpoint.UserInfo))
                throw new InvalidOperationException("OLLAMA_BASE_URL must be an HTTP or HTTPS endpoint without embedded credentials.");
            var model = builder.Configuration["OLLAMA_MODEL"] ?? "gemma4:e2b";
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("OLLAMA_MODEL must not be empty.");
            var connectTimeout = WebSettings.ReadTimeout(builder.Configuration["OLLAMA_CONNECT_TIMEOUT"], TimeSpan.FromSeconds(5));
            var readTimeout = WebSettings.ReadTimeout(builder.Configuration["OLLAMA_READ_TIMEOUT"], TimeSpan.FromMinutes(5));
            var pollDelay = WebSettings.ReadPollDelay(builder.Configuration["CAMPAIGN_WORKER_POLL_DELAY"]);
            var metadataLogging = WebSettings.ReadBoolean(builder.Configuration["DM_AI_LOGGING_ENABLED"], false);
            builder.Services.AddSingleton<IChatClient>(services =>
            {
                var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = connectTimeout })
                {
                    BaseAddress = endpoint,
                    Timeout = readTimeout
                };
                IChatClient client = new OllamaApiClient(http, model);
                if (metadataLogging)
                    client = new MetadataChatClient(client, services.GetRequiredService<ILogger<MetadataChatClient>>());
                return new RetryChatClient(client);
            });
            builder.Services.AddSingleton<DungeonMasterService>();
            builder.Services.AddSingleton<IHostedService>(services => new CampaignWorker(
                services.GetRequiredService<ActionQueue>(), services.GetRequiredService<DungeonMasterService>(),
                services.GetRequiredService<ILogger<CampaignWorker>>(), pollDelay));
        }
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
        app.MapGet("/actuator/health", async (NpgsqlDataSource database, ILoggerFactory loggerFactory, CancellationToken ct) =>
        {
            try
            {
                await using var command = database.CreateCommand("SELECT 1");
                await command.ExecuteScalarAsync(ct);
                return Results.Ok(new { status = "UP" });
            }
            catch (NpgsqlException exception)
            {
                loggerFactory.CreateLogger("Readiness").LogError("Database readiness failed ({FailureType}).", exception.GetType().Name);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }).AllowAnonymous();
        app.MapRazorPages();
        await app.RunAsync();
    }
}
