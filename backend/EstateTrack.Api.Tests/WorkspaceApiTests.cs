using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EstateTrack.Api.Data;
using EstateTrack.Api.Domain;
using EstateTrack.Api.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace EstateTrack.Api.Tests;

public sealed class WorkspaceApiTests
{
    internal static WebApplicationFactory<Program> CreateFactory(string? syncToken = null)
    {
        var dbName = "estate-test-" + Guid.NewGuid().ToString("N");
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Estate:DemoPin", "2026");
            if (syncToken is not null)
            {
                builder.UseSetting("Estate:SyncToken", syncToken);
            }

            builder.ConfigureServices(services =>
            {
                var toRemove = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<EstateDbContext>) ||
                        d.ServiceType == typeof(IDbContextOptionsConfiguration<EstateDbContext>))
                    .ToList();
                foreach (var d in toRemove)
                {
                    services.Remove(d);
                }

                services.AddDbContext<EstateDbContext>(options =>
                    options.UseInMemoryDatabase(dbName));
            });
        });
    }

    private static async Task<string> SignInAsync(HttpClient client, string role, string pin = "2026")
    {
        var res = await client.PostAsJsonAsync("/api/auth/login", new { role, pin });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<LoginResponse>(EstateCalculations.JsonOptions);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrEmpty(body.Token));
        return body.Token;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? token = null,
        object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: EstateCalculations.JsonOptions);
        }

        return await client.SendAsync(req);
    }

    [Fact]
    public async Task LoginSessionsAndWorkspaceRead()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/workspace")).StatusCode);

        var badPin = await client.PostAsJsonAsync("/api/auth/login", new { role = "Estate Manager", pin = "0000" });
        Assert.Equal(HttpStatusCode.Unauthorized, badPin.StatusCode);

        var token = await SignInAsync(client, "Estate Manager");
        var wsRes = await SendAsync(client, HttpMethod.Get, "/api/workspace", token);
        Assert.Equal(HttpStatusCode.OK, wsRes.StatusCode);

        var ws = await wsRes.Content.ReadFromJsonAsync<WorkspaceResponse>(EstateCalculations.JsonOptions);
        Assert.NotNull(ws);
        Assert.Equal(128, ws.Workers.Count);
        Assert.Equal(2, ws.Sheets.Count);
        Assert.Equal("Estate Manager", ws.Role);
        Assert.Equal("English", ws.Language);
        Assert.Equal(18, ws.Rates.Norm);

        var meRes = await SendAsync(client, HttpMethod.Get, "/api/auth/me", token);
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);

        var logoutRes = await SendAsync(client, HttpMethod.Post, "/api/auth/logout", token);
        Assert.Equal(HttpStatusCode.OK, logoutRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/api/workspace", token)).StatusCode);
    }

    [Fact]
    public async Task WorkersEntriesSheetsAndRolePermissions()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var manager = await SignInAsync(client, "Estate Manager");
        var supervisor = await SignInAsync(client, "Field Supervisor");

        var worker = new { id = "ET-TEST1", name = "Test Worker", division = "Lower Division", rate = 1600, active = true };
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Post, "/api/workers", supervisor, worker)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, "/api/workers", manager, worker)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Post, "/api/workers", manager, worker)).StatusCode);

        // Editing worker
        var editRes = await SendAsync(client, HttpMethod.Put, "/api/workers/ET-TEST1", manager, new { id = "ET-TEST1", name = "Test Worker", division = "Lower Division", rate = 1600, active = false });
        Assert.Equal(HttpStatusCode.OK, editRes.StatusCode);
        var edited = await editRes.Content.ReadFromJsonAsync<WorkerRecord>(EstateCalculations.JsonOptions);
        Assert.NotNull(edited);
        Assert.False(edited.Active);

        // Seeded worker with attendance history cannot be deleted
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Delete, "/api/workers/ET-1001", manager)).StatusCode);

        // Entries
        var entryPayload = new { entries = new[] { new { date = "2026-12-01", workerId = "ET-TEST1", status = "Present", kg = 24, block = "Block 2" } } };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, "/api/entries", supervisor, entryPayload)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Put, "/api/entries", supervisor, new
        {
            entries = new[] { new { date = "2026-12-01", workerId = "ET-TEST1", status = "Late", kg = 24, block = "Block 2" } }
        })).StatusCode);

        // Worker with recorded entry cannot be deleted
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Delete, "/api/workers/ET-TEST1", manager)).StatusCode);

        // Fresh worker with no entries CAN be deleted by manager
        var tempWorker = new { id = "ET-TEMP1", name = "Temp Worker", division = "Upper Division", rate = 1500, active = true };
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, "/api/workers", manager, tempWorker)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Delete, "/api/workers/ET-TEMP1", manager)).StatusCode);

        // Wage sheets
        var period = new { division = "Lower Division", start = "2026-12-01", end = "2026-12-01" };
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Post, "/api/sheets", supervisor, period)).StatusCode);

        var sheetRes = await SendAsync(client, HttpMethod.Post, "/api/sheets", manager, period);
        Assert.Equal(HttpStatusCode.Created, sheetRes.StatusCode);
        var sheet = await sheetRes.Content.ReadFromJsonAsync<WageSheet>(EstateCalculations.JsonOptions);
        Assert.NotNull(sheet);
        Assert.Single(sheet.Rows);
        Assert.Equal("ET-TEST1", sheet.Rows[0].Id);

        // Overlapping sheet rejected
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Post, "/api/sheets", manager, period)).StatusCode);

        // Rejection without reason fails with 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, HttpMethod.Patch, $"/api/sheets/{sheet.Id}", manager, new { status = "Rejected" })).StatusCode);

        // Approve succeeds, then approved sheet cannot be deleted
        var approveRes = await SendAsync(client, HttpMethod.Patch, $"/api/sheets/{sheet.Id}", manager, new { status = "Approved" });
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<WageSheet>(EstateCalculations.JsonOptions);
        Assert.Equal("Approved", approved?.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, HttpMethod.Delete, $"/api/sheets/{sheet.Id}", manager)).StatusCode);

        // Settings
        var newRates = new { rates = new { norm = 20, bonus = 70, employee = 8, employer = 12, etf = 3 } };
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Put, "/api/settings", supervisor, newRates)).StatusCode);
        var settingsRes = await SendAsync(client, HttpMethod.Put, "/api/settings", manager, newRates);
        Assert.Equal(HttpStatusCode.OK, settingsRes.StatusCode);
        var savedSettings = await settingsRes.Content.ReadFromJsonAsync<SettingsResponse>(EstateCalculations.JsonOptions);
        Assert.Equal(20, savedSettings?.Rates?.Norm);

        // Activity
        var actRes = await SendAsync(client, HttpMethod.Post, "/api/activity", manager, new { title = "Test activity", detail = "Details", view = "Workers" });
        Assert.Equal(HttpStatusCode.Created, actRes.StatusCode);

        // Final workspace snapshot reflects all mutations
        var ws = await (await SendAsync(client, HttpMethod.Get, "/api/workspace", manager))
            .Content.ReadFromJsonAsync<WorkspaceResponse>(EstateCalculations.JsonOptions);
        Assert.NotNull(ws);
        Assert.Equal(24, ws.Changes["2026-12-01/ET-TEST1"].Kg);
        Assert.Equal(20, ws.Rates.Norm);
        Assert.Equal("ET-TEST1", ws.Workers[0].Id);
        Assert.Equal("Test activity", ws.Activity[0].Title);
    }

    [Fact]
    public async Task UnknownApiRouteReturnsJson404()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var res = await client.GetAsync("/api/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Not found", json.GetProperty("error").GetString());
    }

    [Fact]
    public void NormalizesPostgresUriConnectionStrings()
    {
        var normalized = PostgresConnectionString.Normalize(
            "postgres://user123:pass%23456@db.prisma.io:5432/postgres?sslmode=require");
        var csb = new Npgsql.NpgsqlConnectionStringBuilder(normalized);
        Assert.Equal("db.prisma.io", csb.Host);
        Assert.Equal(5432, csb.Port);
        Assert.Equal("postgres", csb.Database);
        Assert.Equal("user123", csb.Username);
        Assert.Equal("pass#456", csb.Password);
        Assert.Equal(Npgsql.SslMode.Require, csb.SslMode);

        var ado = "Host=localhost;Port=5432;Database=estatetrack;Username=postgres;Password=postgres";
        Assert.Equal(ado, PostgresConnectionString.Normalize(ado));
    }
}
