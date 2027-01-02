using System.Collections.Concurrent;
using EstateTrack.Api.Domain;

namespace EstateTrack.Api.Services;

public sealed class LoginRateLimiter
{
    private sealed record AttemptRecord(int Count, DateTimeOffset At);
    private readonly ConcurrentDictionary<string, AttemptRecord> _attempts = new(StringComparer.Ordinal);

    public void EnsureNotLocked(string role)
    {
        if (_attempts.TryGetValue(role, out var attempt) &&
            attempt.Count >= 5 &&
            DateTimeOffset.UtcNow - attempt.At < TimeSpan.FromSeconds(60))
        {
            throw new ApiException(429, "Too many attempts. Try again in a minute.");
        }
    }

    public void RecordFailure(string role)
    {
        var next = _attempts.TryGetValue(role, out var prev) ? prev.Count + 1 : 1;
        _attempts[role] = new AttemptRecord(next, DateTimeOffset.UtcNow);
    }

    public void Reset(string role) => _attempts.TryRemove(role, out _);
}
