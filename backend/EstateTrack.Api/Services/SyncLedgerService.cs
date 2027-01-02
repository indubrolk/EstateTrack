using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EstateTrack.Api.Data;
using EstateTrack.Api.Data.Entities;
using EstateTrack.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace EstateTrack.Api.Services;

public sealed partial class SyncLedgerService(EstateDbContext db)
{
    private static readonly HashSet<string> ValidKinds = new(StringComparer.Ordinal)
    {
        "facts",
        "correction",
        "override",
        "rule",
        "legacy_import",
    };

    private static readonly JsonSerializerOptions CanonicalOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"^[\da-f-]{36}$", RegexOptions.IgnoreCase)]
    private static partial Regex EventIdRegex();

    public async Task<List<string>> IngestAsync(JsonElement eventsElement, CancellationToken ct = default)
    {
        if (eventsElement.ValueKind != JsonValueKind.Array || eventsElement.GetArrayLength() > 100)
        {
            throw new ApiException(409, "Expected up to 100 events");
        }

        // Validate and stage the entire batch atomically before committing.
        var accepted = new List<string>();
        var stagedById = new Dictionary<string, SyncEventEntity>(StringComparer.Ordinal);
        var toInsert = new List<SyncEventEntity>();

        foreach (var ev in eventsElement.EnumerateArray())
        {
            if (ev.ValueKind != JsonValueKind.Object)
            {
                throw new ApiException(409, "Invalid record envelope");
            }

            if (!TryGetString(ev, "event_id", out var eventId) || !EventIdRegex().IsMatch(eventId) ||
                !TryGetString(ev, "stream_id", out var streamId) || streamId.Length > 250 ||
                !TryGetString(ev, "kind", out var kind) || !ValidKinds.Contains(kind) ||
                !ev.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object ||
                !TryGetString(ev, "created_at", out var createdAt) || !DateTimeOffset.TryParse(createdAt, out _))
            {
                throw new ApiException(409, "Invalid record envelope");
            }

            string? previousEventId = null;
            if (ev.TryGetProperty("previous_event_id", out var prevProp))
            {
                if (prevProp.ValueKind == JsonValueKind.String)
                {
                    previousEventId = prevProp.GetString();
                }
                else if (prevProp.ValueKind != JsonValueKind.Null)
                {
                    throw new ApiException(409, "Invalid record envelope");
                }
            }

            if (kind is "correction" or "override")
            {
                if (!TryGetString(payload, "reason", out var reason) ||
                    string.IsNullOrWhiteSpace(reason) ||
                    string.IsNullOrEmpty(previousEventId))
                {
                    throw new ApiException(409, "Corrections and overrides require a parent and reason");
                }
            }

            var canonicalBody = CanonicalizeJson(ev);

            // Check idempotency against staged events or database
            if (stagedById.TryGetValue(eventId, out var stagedExisting))
            {
                if (!string.Equals(stagedExisting.Body, canonicalBody, StringComparison.Ordinal))
                {
                    throw new ApiException(409, "An event ID cannot be reused with different content");
                }

                accepted.Add(eventId);
                continue;
            }

            var existingBody = await db.Events.AsNoTracking()
                .Where(e => e.EventId == eventId)
                .Select(e => e.Body)
                .FirstOrDefaultAsync(ct);

            if (existingBody is not null)
            {
                if (!string.Equals(existingBody, canonicalBody, StringComparison.Ordinal))
                {
                    throw new ApiException(409, "An event ID cannot be reused with different content");
                }

                accepted.Add(eventId);
                continue;
            }

            // Validate parent link exists in staged batch or database and belongs to same stream
            if (previousEventId is not null)
            {
                string? parentStream;
                if (stagedById.TryGetValue(previousEventId, out var stagedParent))
                {
                    parentStream = stagedParent.StreamId;
                }
                else
                {
                    parentStream = await db.Events.AsNoTracking()
                        .Where(e => e.EventId == previousEventId)
                        .Select(e => e.StreamId)
                        .FirstOrDefaultAsync(ct);
                }

                if (parentStream is null || !string.Equals(parentStream, streamId, StringComparison.Ordinal))
                {
                    throw new ApiException(409, "Parent is missing or belongs to a different record");
                }
            }

            var entity = new SyncEventEntity
            {
                EventId = eventId,
                StreamId = streamId,
                PreviousEventId = previousEventId,
                Body = canonicalBody,
                ReceivedAt = DateTimeOffset.UtcNow,
            };

            stagedById[eventId] = entity;
            toInsert.Add(entity);
            accepted.Add(eventId);
        }

        if (toInsert.Count > 0)
        {
            if (db.Database.IsRelational())
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                db.Events.AddRange(toInsert);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                db.Events.AddRange(toInsert);
                await db.SaveChangesAsync(ct);
            }
        }

        return accepted;
    }

    public static string CanonicalizeJson(JsonElement element)
    {
        var node = CanonicalizeNode(element);
        return node is null ? "null" : node.ToJsonString(CanonicalOptions);
    }

    private static JsonNode? CanonicalizeNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    obj[prop.Name] = CanonicalizeNode(prop.Value);
                }
                return obj;

            case JsonValueKind.Array:
                var arr = new JsonArray();
                foreach (var item in element.EnumerateArray())
                {
                    arr.Add(CanonicalizeNode(item));
                }
                return arr;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;

            default:
                return JsonNode.Parse(element.GetRawText());
        }
    }

    private static bool TryGetString(JsonElement obj, string propertyName, out string value)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? "";
            return true;
        }

        value = "";
        return false;
    }
}
