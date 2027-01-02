using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EstateTrack.Api.Data;
using EstateTrack.Api.Domain;
using EstateTrack.Api.Models;
using EstateTrack.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Load optional gitignored local overrides (e.g. Prisma Postgres credentials).
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// Honor ASPNETCORE_URLS, or fall back to API_PORT / PORT / 8788 on loopback.
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    var port = Environment.GetEnvironmentVariable("API_PORT")
        ?? Environment.GetEnvironmentVariable("PORT")
        ?? "8788";
    builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
}

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("LocalDev", policy =>
    {
        policy
            .SetIsOriginAllowed(origin =>
                Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                (uri.Host is "localhost" or "127.0.0.1"))
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var rawConnectionString = builder.Configuration["DATABASE_URL"]
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=estatetrack;Username=postgres;Password=postgres";
var connectionString = PostgresConnectionString.Normalize(rawConnectionString);

var demoPin = builder.Configuration["ESTATE_DEMO_PIN"]
    ?? builder.Configuration["Estate:DemoPin"]
    ?? "2026";
var syncToken = builder.Configuration["ESTATE_SYNC_TOKEN"]
    ?? builder.Configuration["Estate:SyncToken"]
    ?? "";

builder.Services.AddDbContext<EstateDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddSingleton<LoginRateLimiter>();
builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddScoped<SyncLedgerService>();

var app = builder.Build();

// Initialize schema, append-only triggers (on PostgreSQL), and initial seed data.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<EstateDbContext>();
    await EstateDbInitializer.InitializeAsync(db, demoPin);
}

app.UseCors("LocalDev");

// Security headers & consistent JSON error mapping.
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";

    try
    {
        await next();
    }
    catch (ApiException ex)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = ex.StatusCode;
            await context.Response.WriteAsJsonAsync(new { error = ex.Message });
        }
    }
    catch (JsonException)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid JSON" });
        }
    }
    catch (BadHttpRequestException ex)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = ex.StatusCode;
            var msg = ex.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? "Request too large"
                : "Invalid JSON";
            await context.Response.WriteAsJsonAsync(new { error = msg });
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Unhandled server error");
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new { error = "Unexpected server error" });
        }
    }
});

// Helper to parse JSON body with a strict byte size limit (default 2 MB).
static async Task<T?> ReadJsonBodyAsync<T>(HttpRequest request, long maxBytes = 2 * 1024 * 1024)
{
    if (request.ContentLength is > 0 && request.ContentLength > maxBytes)
    {
        throw new ApiException(StatusCodes.Status413PayloadTooLarge, "Request too large");
    }

    using var ms = new MemoryStream();
    var buffer = new byte[16 * 1024];
    long total = 0;
    int read;
    while ((read = await request.Body.ReadAsync(buffer)) > 0)
    {
        total += read;
        if (total > maxBytes)
        {
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, "Request too large");
        }

        ms.Write(buffer, 0, read);
    }

    if (total == 0)
    {
        return default;
    }

    return JsonSerializer.Deserialize<T>(ms.GetBuffer().AsSpan(0, (int)total), EstateCalculations.JsonOptions);
}

var api = app.MapGroup("/api");

// Health & Auth
api.MapGet("/health", () => Results.Ok(new { ok = true }));

api.MapPost("/auth/login", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var body = await ReadJsonBodyAsync<LoginRequest>(req);
    return Results.Ok(await ws.LoginAsync(body, ct));
});

api.MapPost("/auth/logout", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    await ws.LogoutAsync(user, ct);
    return Results.Ok(new { ok = true });
});

api.MapGet("/auth/me", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    return Results.Ok(new { role = user.Role, name = user.Name });
});

// Workspace snapshot
api.MapGet("/workspace", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    return Results.Ok(await ws.GetWorkspaceAsync(user, ct));
});

// Workers
api.MapPost("/workers", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<WorkerInput>(req);
    var created = await ws.SaveWorkerAsync(user, body, null, ct);
    return Results.Created($"/api/workers/{Uri.EscapeDataString(created.Id)}", created);
});

api.MapPut("/workers/{id}", async (string id, HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<WorkerInput>(req);
    return Results.Ok(await ws.SaveWorkerAsync(user, body, id, ct));
});

api.MapDelete("/workers/{id}", async (string id, HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    return Results.Ok(await ws.DeleteWorkerAsync(user, id, ct));
});

// Attendance & harvest entries
api.MapPut("/entries", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<EntriesRequest>(req);
    return Results.Ok(await ws.SaveEntriesAsync(user, body?.Entries, ct));
});

// Payroll wage sheets
api.MapPost("/sheets", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<CreateSheetRequest>(req);
    var created = await ws.CreateSheetAsync(user, body, ct);
    return Results.Created($"/api/sheets/{Uri.EscapeDataString(created.Id)}", created);
});

api.MapPatch("/sheets/{id}", async (string id, HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<DecideSheetRequest>(req);
    return Results.Ok(await ws.DecideSheetAsync(user, id, body, ct));
});

api.MapDelete("/sheets/{id}", async (string id, HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    return Results.Ok(await ws.DeleteSheetAsync(user, id, ct));
});

// Settings & activity
api.MapPut("/settings", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    var user = await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<SettingsInput>(req);
    return Results.Ok(await ws.SaveSettingsAsync(user, body, ct));
});

api.MapPost("/activity", async (HttpRequest req, WorkspaceService ws, CancellationToken ct) =>
{
    await ws.AuthenticateAsync(req.Headers.Authorization, ct);
    var body = await ReadJsonBodyAsync<ActivityInput>(req);
    var created = await ws.AddActivityAsync(body, ct);
    return Results.Created($"/api/activity/{Uri.EscapeDataString(created.Id)}", created);
});

// Mobile append-only sync endpoint (compatible with apps/mobile)
app.MapPost("/sync", async (HttpRequest req, SyncLedgerService ledger, CancellationToken ct) =>
{
    if (syncToken.Length < 24)
    {
        return Results.Json(
            new { error = "Set ESTATE_SYNC_TOKEN (at least 24 characters) to enable /sync" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var expected = Encoding.UTF8.GetBytes($"Bearer {syncToken}");
    var supplied = Encoding.UTF8.GetBytes(req.Headers.Authorization.ToString());
    if (supplied.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(supplied, expected))
    {
        return Results.Json(new { error = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    try
    {
        using var doc = await ReadJsonBodyAsync<JsonDocument>(req, maxBytes: 1024 * 1024);
        if (doc is null || !doc.RootElement.TryGetProperty("events", out var eventsProp))
        {
            return Results.Json(
                new { error = "Batch rejected; check record format, parent links, and immutable IDs" },
                statusCode: StatusCodes.Status409Conflict);
        }

        var acceptedIds = await ledger.IngestAsync(eventsProp, ct);
        return Results.Ok(new { accepted_ids = acceptedIds });
    }
    catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return Results.Json(new { error = "Batch too large" }, statusCode: StatusCodes.Status413PayloadTooLarge);
    }
    catch
    {
        return Results.Json(
            new { error = "Batch rejected; check record format, parent links, and immutable IDs" },
            statusCode: StatusCodes.Status409Conflict);
    }
});

// Fallback JSON 404 for unknown API paths
api.MapFallback(() => Results.Json(new { error = "Not found" }, statusCode: StatusCodes.Status404NotFound));

app.Run();

public partial class Program { }
