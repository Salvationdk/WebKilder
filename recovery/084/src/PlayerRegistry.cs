using System;
using System.Collections.Generic;
using System.Linq;

namespace WebKilder;

internal enum CandidateFormat { Unknown, Mp4, Hls, Dash }

internal sealed record PlayerCandidate(
    string MediaId, string ProviderId, string PlayerId,
    CandidateFormat Format, int Priority,
    DateTimeOffset? LastSuccess = null,
    int FailureCount = 0,
    DateTimeOffset? RetryAfter = null);

internal static class PlayerRegistry
{
    internal static PlayerCandidate[] Eligible(IEnumerable<PlayerCandidate> candidates,
        string mediaId, DateTimeOffset now) =>
        candidates.Where(c => c.MediaId == mediaId &&
            (c.RetryAfter == null || c.RetryAfter <= now))
        .OrderBy(c => c.Priority)
        .ThenByDescending(c => c.LastSuccess)
        .ThenBy(c => c.FailureCount)
        .ThenBy(c => c.ProviderId, StringComparer.Ordinal)
        .ThenBy(c => c.PlayerId, StringComparer.Ordinal).ToArray();

    internal static PlayerCandidate Success(PlayerCandidate c, DateTimeOffset now) =>
        c with { LastSuccess = now, FailureCount = 0, RetryAfter = null };

    internal static PlayerCandidate Failure(PlayerCandidate c, DateTimeOffset now)
    {
        int count = Math.Clamp(c.FailureCount, 0, 29) + 1;
        return c with { FailureCount = count,
            RetryAfter = now.AddSeconds(Math.Min(3600, 30 * Math.Pow(2, Math.Min(count - 1, 7)))) };
    }
}
