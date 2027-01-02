using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EstateTrack.Api.Data;
using EstateTrack.Api.Domain;
using EstateTrack.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace EstateTrack.Api.Tests;

public sealed class SyncLedgerTests
{
    private static JsonElement MakeEvent(
        string? eventId = null,
        string streamId = "work:1:2026-11-18",
        string? previousEventId = null,
        string kind = "facts",
        object? payload = null)
    {
        var obj = new
        {
            event_id = eventId ?? Guid.NewGuid().ToString(),
            stream_id = streamId,
            previous_event_id = previousEventId,
            kind,
            created_at = DateTimeOffset.UtcNow.ToString("O"),
            payload = payload ?? new { facts = new { attended = true } },
        };
        return JsonSerializer.SerializeToElement(obj);
    }

    [Fact]
    public async Task IdempotentRetriesAppendOnlyCorrectionsAndConflicts()
    {
        var options = new DbContextOptionsBuilder<EstateDbContext>()
            .UseInMemoryDatabase("sync-ledger-" + Guid.NewGuid().ToString("N"))
            .Options;

        await using var db = new EstateDbContext(options);
        var ledger = new SyncLedgerService(db);

        var original = MakeEvent();
        var originalId = original.GetProperty("event_id").GetString()!;

        Assert.Equal([originalId], await ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { original })));
        // Idempotent retry
        Assert.Equal([originalId], await ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { original })));
        Assert.Equal(1, await db.Events.CountAsync());

        // Reusing an event_id with different payload must throw
        var mutated = MakeEvent(eventId: originalId, payload: new { changed = true });
        await Assert.ThrowsAsync<ApiException>(() => ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { mutated })));

        // Valid correction appends
        var corrected = MakeEvent(
            previousEventId: originalId,
            kind: "correction",
            payload: new { reason = "Scale reading corrected" });
        await ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { corrected }));
        Assert.Equal(2, await db.Events.CountAsync());

        // Append-only DbContext enforcement rejects UPDATE and DELETE on Events
        var stored = await db.Events.FirstAsync();
        stored.Body = "{}";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(stored).State = EntityState.Unchanged;

        db.Events.Remove(stored);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(stored).State = EntityState.Unchanged;

        // Branching override from same parent is preserved
        var branch = MakeEvent(
            previousEventId: originalId,
            kind: "override",
            payload: new { reason = "Second device correction" });
        await ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { branch }));
        Assert.Equal(2, await db.Events.CountAsync(e => e.PreviousEventId == originalId));

        // Blank reason on override must fail
        var badOverride = MakeEvent(
            previousEventId: originalId,
            kind: "override",
            payload: new { reason = "   " });
        await Assert.ThrowsAsync<ApiException>(() => ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { badOverride })));

        // Batch atomicity: if second event references missing parent, first event is NOT inserted
        var batchGood = MakeEvent();
        var batchBad = MakeEvent(previousEventId: Guid.NewGuid().ToString());
        await Assert.ThrowsAsync<ApiException>(() => ledger.IngestAsync(JsonSerializer.SerializeToElement(new[] { batchGood, batchBad })));
        Assert.Equal(3, await db.Events.CountAsync());
    }

    [Fact]
    public async Task HttpAuthenticationAndAcknowledgements()
    {
        const string token = "test-only-token-12345678901234567890";
        await using var factory = WorkspaceApiTests.CreateFactory(syncToken: token);
        using var client = factory.CreateClient();

        // Missing auth -> 401
        var unauth = await client.PostAsJsonAsync("/sync", new { events = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Authorized batch -> 200 with accepted_ids
        var record = MakeEvent();
        var recordId = record.GetProperty("event_id").GetString()!;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/sync");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = JsonContent.Create(new { events = new[] { record } });

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var accepted = body.GetProperty("accepted_ids").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal([recordId], accepted);
    }
}
