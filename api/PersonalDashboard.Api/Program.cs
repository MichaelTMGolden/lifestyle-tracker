using System.Text.Json.Serialization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using PersonalDashboard.Api.Alerts;
using PersonalDashboard.Api.AssistantChat;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Garmin;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Nutrition;
using PersonalDashboard.Api.OpenQuestions;
using PersonalDashboard.Api.PersonalInbox;
using PersonalDashboard.Api.Reviews;
using PersonalDashboard.Api.WorkBrief;

var builder = WebApplication.CreateBuilder(args);

// Hosts like Render assign the listening port via $PORT. Bind to it in
// production; locally PORT is unset and launchSettings (:5080) is used.
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrEmpty(port)) builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Optional shared-password gate. Set APP_PASSWORD in production to require login;
// leave it unset (local dev) to disable the gate entirely.
var appPassword = Environment.GetEnvironmentVariable("APP_PASSWORD");

// Serialize enums (ScheduleCategory, SourceKind) as their string names so the
// frontend gets "Training"/"Music" rather than 0/1.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Connection string precedence: configured "Postgres" → DATABASE_URL (managed
// hosts hand you a postgres:// URL) → local docker-compose default.
var rawConn = builder.Configuration.GetConnectionString("Postgres")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? "Host=localhost;Port=5432;Database=personal_dashboard;Username=dashboard;Password=dashboard";
var connectionString = NormalizePostgres(rawConn);

builder.Services.AddDbContext<AppDbContext>(opt => opt.UseNpgsql(connectionString));

// Allow the Vite dev server to call the API during development.
const string DevCors = "dev-cors";
builder.Services.AddCors(opt => opt.AddPolicy(DevCors, p => p
    .WithOrigins("http://localhost:5173")
    .AllowAnyHeader()
    .AllowAnyMethod()));

builder.Services.AddEndpointsApiExplorer();

// Compress API responses (metric series / music lists can be large).
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "application/json" });
});

// Food-database lookup (server-side proxy over Open Food Facts + USDA). Calls
// run here, never the browser, so the USDA key stays server-side and we set a
// descriptive User-Agent that OFF requires. USDA key lives in user-secrets / env
// under "Usda:ApiKey" (see README) — absent key just disables the USDA source.
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient("off", c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("PersonalDashboard/0.1 (self-hosted; contact: local@dev)");
    c.Timeout = TimeSpan.FromSeconds(6);
});
builder.Services.AddHttpClient("usda", c => c.Timeout = TimeSpan.FromSeconds(6));
builder.Services.AddSingleton<FoodSearchService>();

// Anomaly/pattern alert detectors. Adding a detector = register it here (one line).
builder.Services.AddSingleton<IAlertDetector, MetricAnomalyDetector>();
builder.Services.AddSingleton<IAlertDetector, SleepDebtDetector>();
builder.Services.AddSingleton<IAlertDetector, StreakBreakDetector>();
builder.Services.AddSingleton<IAlertDetector, GoalOffPaceDetector>();
builder.Services.AddSingleton<AlertService>();

// Weekly review generation requires its own opt-in and a server-side provider key.
builder.Services.AddSingleton<ReviewSynthesisService>();
builder.Services.AddScoped<WorkConnections>();
builder.Services.AddScoped<IWorkTokenSource>(sp => sp.GetRequiredService<WorkConnections>());
builder.Services.AddScoped<WorkBriefGenerator>();
builder.Services.AddScoped<DailyBriefRefresh>();
builder.Services.AddScoped<DayPlanService>();
builder.Services.AddScoped<WhatsAppSidecarClient>();
builder.Services.AddScoped<OpenQuestionSyncService>();
if (!string.IsNullOrWhiteSpace(appPassword))
    builder.Services.AddHostedService<DailyBriefSchedule>();
if (!string.IsNullOrWhiteSpace(appPassword) || builder.Configuration.GetValue("OPEN_QUESTIONS_SCHEDULE_ENABLED", false))
    builder.Services.AddHostedService<OpenQuestionSchedule>();
builder.Services.AddScoped<AssistantChatService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ChatAudit>();
builder.Services.AddHostedService<ChatAuditCleanup>();
builder.Services.AddSingleton<ChatReviewSchedule>();
if (!string.IsNullOrWhiteSpace(appPassword))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ChatReviewSchedule>());
builder.Services.AddScoped<GmailInbox>();
builder.Services.AddDataProtection();
builder.Services.AddScoped<ChatActions>();
builder.Services.AddHttpClient("work-oauth", client => client.Timeout = TimeSpan.FromSeconds(30))
    .RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("WorkBriefHttp", client =>
{
    client.Timeout = TimeSpan.FromSeconds(90);
    client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
}).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Data-source providers. Garmin import is live today; the rest are labelled
// seams that go live by implementing IDataProvider + flipping Configured.
builder.Services.AddHttpClient(); // for calling the Garmin sidecar
builder.Services.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("hevy", c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient("strava", c => c.Timeout = TimeSpan.FromSeconds(25));
builder.Services.AddSingleton<PersonalDashboard.Api.Push.PushSender>();
builder.Services.AddSingleton<PersonalDashboard.Api.Push.ReminderService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PersonalDashboard.Api.Push.ReminderService>()); // habit reminders, once a minute
// Practise Hub commitment reviews: a no-op until the owner consents and picks a channel and timing.
builder.Services.AddSingleton<PersonalDashboard.Api.PractiseHubV2.ICommitmentNotifier, PersonalDashboard.Api.PractiseHubV2.PushCommitmentNotifier>();
builder.Services.AddHostedService<PersonalDashboard.Api.PractiseHubV2.CommitmentReminderService>();
if (ReviewSynthesisService.IsOptedIn(builder.Configuration))
    builder.Services.AddHostedService<WeeklyReviewSchedule>();
builder.Services.AddHostedService<ConnectionsAutoSync>(); // periodic Garmin + Google sync (default 1h)
builder.Services.AddSingleton<IDataProvider, GarminImportProvider>();
builder.Services.AddSingleton<IDataProvider>(new PendingProvider(
    SourceKind.GoogleCalendar, "Google Calendar", ProviderMode.Api, "awaiting OAuth credentials"));
builder.Services.AddSingleton<IDataProvider>(new PendingProvider(
    SourceKind.Spotify, "Spotify", ProviderMode.Api, "awaiting OAuth credentials"));
builder.Services.AddSingleton<IDataProvider>(new PendingProvider(
    SourceKind.SpotifyArtist, "Spotify for Artists", ProviderMode.Manual,
    "manual entry — no public artist API; a paid stats API is a later drop-in", configured: true));
builder.Services.AddSingleton<IDataProvider>(new PendingProvider(
    SourceKind.Manual, "Manual entry", ProviderMode.Manual, "always on — weight, to-dos & habits by hand", configured: true));

var app = builder.Build();

// Apply migrations and seed dummy data on startup (dev convenience).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    // Invented history is a local development convenience. Production defaults
    // to the real scaffold only; a demo deployment can explicitly opt in.
    var seedDummy = app.Configuration.GetValue("SEED_DUMMY_DATA", app.Environment.IsDevelopment());
    await DataSeeder.SeedAsync(db, seedDummy);

    // CLI: `dotnet run -- migrate-only`
    // Runs exactly the startup database work above (migrations + seeding), then
    // exits. tools/db/migration-check.ps1 uses it against a restored backup.
    if (args.Length > 0 && args[0] == "migrate-only")
    {
        var applied = await db.Database.GetAppliedMigrationsAsync();
        Console.WriteLine($"[migrate-only] schema at {applied.LastOrDefault()}");
        return;
    }

    // Keep prior-day tasks so the user can carry them forward or archive them.

    // CLI: `dotnet run -- import-garmin <dir> [--keep-dates]`
    // Imports Garmin CSVs then exits without starting the web server.
    if (args.Length > 0 && args[0] == "import-garmin")
    {
        var dir = args.Length > 1 && !args[1].StartsWith("--")
            ? args[1]
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var keepDates = args.Contains("--keep-dates");

        var importer = new GarminCsvImporter(db);
        var result = await importer.ImportAsync(dir, shiftToToday: !keepDates);
        Console.WriteLine($"[garmin] {result.HealthDays} health days, {result.SleepDays} sleep days, " +
                          $"{result.SamplesWritten} samples written. {result.Notes}");
        return;
    }
}

app.UseResponseCompression();
// Serve the built React SPA (copied into wwwroot by the Docker image). No-op in
// dev where the SPA runs on the Vite server instead.
app.UseDefaultFiles();
// Static files only serve known types; make sure the PWA manifest is one of them.
var staticTypes = new FileExtensionContentTypeProvider();
staticTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = staticTypes,
    // The service worker must be revalidated on every check so a deploy reaches installed apps.
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name == "sw.js") ctx.Context.Response.Headers.CacheControl = "no-cache";
    },
});
app.UseCors(DevCors);

// --- Shared-password gate (only enforced when APP_PASSWORD is set) ---
// Protects every /api/* route except the auth endpoints themselves. The cookie
// holds a hash of the password, never the password itself.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    var workBrief = ctx.Request.Path.StartsWithSegments("/api/work-brief");
    var assistantChat = ctx.Request.Path.StartsWithSegments("/api/assistant");
    if (workBrief || assistantChat)
    {
        ctx.Response.Headers.CacheControl = "private, no-store";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (string.IsNullOrWhiteSpace(appPassword) && !(app.Environment.IsDevelopment()
            && ctx.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address)))
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await ctx.Response.WriteAsJsonAsync(new { error = "Configure dashboard sign-in to use this feature." });
            return;
        }
    }
    if (!string.IsNullOrEmpty(appPassword)
        && path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase)
        // The phone's workout upload checks its own key (exact path only).
        && !string.Equals(path, PersonalDashboard.Api.Endpoints.WorkoutEndpoints.IngestPath, StringComparison.OrdinalIgnoreCase)
        // Practise Hub's session upload checks its own key too (exact path only).
        && !string.Equals(path, PersonalDashboard.Api.Endpoints.PractiseHubEndpoints.IngestPath, StringComparison.OrdinalIgnoreCase)
        // The paired Practise Hub v2 exchange checks its own scoped pairing credential (exact method and path).
        && !PersonalDashboard.Api.PractiseHubV2.PractiseHubV2Gate.IsExchange(ctx.Request.Method, path)
        && !(HttpMethods.IsPost(ctx.Request.Method) && string.Equals(path, OpenQuestionEndpoints.WhatsAppIngestPath, StringComparison.OrdinalIgnoreCase))
        && !(HttpMethods.IsPost(ctx.Request.Method) && string.Equals(path, AgentLogStore.IngestPath, StringComparison.Ordinal))
        && !(HttpMethods.IsGet(ctx.Request.Method) && string.Equals(path, AgentLogStore.TodayPath, StringComparison.Ordinal)))
    {
        if (ctx.Request.Cookies["pd_auth"] != AuthToken(appPassword!))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "unauthorized" });
            return;
        }
    }
    switch (PersonalDashboard.Api.PractiseHubV2.PractiseHubV2Gate.Decide(ctx.Request.Method, path, !string.IsNullOrEmpty(appPassword),
        ctx.Request.Headers["X-Dashboard-Action"].FirstOrDefault()))
    {
        case PersonalDashboard.Api.PractiseHubV2.PractiseHubV2Gate.Decision.NeedsSignIn:
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await ctx.Response.WriteAsJsonAsync(new { error = "Configure dashboard sign-in to manage pairings." });
            return;
        case PersonalDashboard.Api.PractiseHubV2.PractiseHubV2Gate.Decision.NeedsDashboardAction:
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = "Open the dashboard to perform this action." });
            return;
    }
    if ((workBrief || assistantChat) && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && ctx.Request.Headers[workBrief ? "X-Work-Brief" : "X-Dashboard-Action"] != "1")
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new { error = "Open the dashboard to perform this action." });
        return;
    }
    await next();
});

app.MapGet("/api/auth/status", (HttpContext ctx) => Results.Ok(new
{
    required = !string.IsNullOrEmpty(appPassword),
    authed = string.IsNullOrEmpty(appPassword) || ctx.Request.Cookies["pd_auth"] == AuthToken(appPassword!),
}));
app.MapPost("/api/auth/login", (LoginInput body, HttpContext ctx) =>
{
    if (string.IsNullOrEmpty(appPassword)) return Results.Ok(new { ok = true });
    if (body?.Password != appPassword) return Results.Json(new { error = "wrong password" }, statusCode: StatusCodes.Status401Unauthorized);
    ctx.Response.Cookies.Append("pd_auth", AuthToken(appPassword!), new CookieOptions
    {
        HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Lax,
        MaxAge = TimeSpan.FromDays(30), Path = "/",
    });
    return Results.Ok(new { ok = true });
});
app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete("pd_auth");
    return Results.Ok(new { ok = true });
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", service = "personal-dashboard-api" }));
app.MapApiEndpoints();
PersonalDashboard.Api.Endpoints.WorkoutEndpoints.MapIngest(app);
PersonalDashboard.Api.Endpoints.PractiseHubEndpoints.MapIngest(app);
PersonalDashboard.Api.PractiseHubV2.PractiseHubV2Endpoints.Map(app);
AgentLogStore.MapIngest(app);
app.MapWhatsAppIngest();
app.MapGroup("/api").MapTodayBundleEndpoints();
var dashboardApi = app.MapGroup("/api");
dashboardApi.MapWorkBrief();
dashboardApi.MapOpenQuestions();
DayPlanService.Map(dashboardApi);
dashboardApi.MapWorkConnections();
dashboardApi.MapAssistantChat();
app.MapSettingsEndpoints();
app.MapSkillProgressEndpoints();
app.MapSongAnvilEndpoints(app.Configuration);
app.MapExportEndpoints();
// An unknown /api path is a 404, not the SPA page (a catch-all ranks below every real route).
app.Map("/api/{**rest}", () => Results.NotFound(new { error = "No such API endpoint." }));
// Anything not an API route or a static file → the SPA entrypoint (client-side routing).
app.MapFallbackToFile("index.html");

app.Run();

// Opaque cookie token derived from the password (so the raw password is never stored
// in the cookie). Deterministic → the server recomputes and compares on each request.
static string AuthToken(string pw) => Convert.ToHexString(
    System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("pd::" + pw)));

// Convert a postgres:// URL (managed hosts) into the key/value form Npgsql wants.
// Pass-through if it's already key/value.
static string NormalizePostgres(string raw)
{
    if (!raw.StartsWith("postgres://") && !raw.StartsWith("postgresql://")) return raw;
    var uri = new Uri(raw);
    var parts = uri.UserInfo.Split(':', 2);
    return new Npgsql.NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Username = Uri.UnescapeDataString(parts[0]),
        Password = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "",
        Database = uri.AbsolutePath.TrimStart('/'),
        SslMode = Npgsql.SslMode.Require, // Require (not VerifyFull) → no cert validation, fine for managed hosts
    }.ConnectionString;
}
