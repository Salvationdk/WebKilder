using System;
using System.Threading;
using System.Threading.Tasks;

namespace WebKilder;

// Implementations must use documented, authorized provider integrations.
internal interface IMediaProviderAdapter
{
    string ProviderId { get; }
    Task<ResolvedMedia?> ResolveAsync(PlayerCandidate candidate, CancellationToken cancellationToken);
}

internal sealed record ResolvedMedia(Uri Address, CandidateFormat Format, DateTimeOffset? ExpiresAt)
{
    internal bool IsCurrent(DateTimeOffset now) =>
        Address.IsAbsoluteUri && Address.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(Address.UserInfo) &&
        (ExpiresAt == null || ExpiresAt > now);
}
