using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Net.Http;

namespace WebKilder;

// One snapshot per lookup. Only opaque identifiers enter the store.
internal sealed class HlsSelection
{
    private sealed class Snapshot(Dictionary<string,Track> tracks) : IMediaProviderAdapter
    {
        public string ProviderId => "legacy-hls";
        public Task<ResolvedMedia?> ResolveAsync(PlayerCandidate candidate, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<ResolvedMedia?>(tracks.TryGetValue(candidate.PlayerId, out var track)
                && Uri.TryCreate(track.Url, UriKind.Absolute, out var uri)
                ? new ResolvedMedia(uri, CandidateFormat.Hls, null) : null);
        }
    }

    private readonly PlayerRegistryStore? store;
    internal HlsSelection(string path)
    {
        try { store = new PlayerRegistryStore(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        { store = null; }
    }

    internal async Task<(Track Track,string Playlist)> SelectAsync(string key, IEnumerable<Track> fresh,
        Func<Track,CancellationToken,Task<string>> verify, CancellationToken ct)
    {
        var tracks = new Dictionary<string,Track>();
        var candidates = new List<PlayerCandidate>();
        var adapter = new Snapshot(tracks);
        var prior = store?.AllFor(key).Where(x => x.ProviderId == adapter.ProviderId)
            .ToDictionary(x => x.PlayerId);
        foreach (var t in fresh.DistinctBy(x => x.Url))
        {
            if (!Uri.TryCreate(t.Url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length != 0) continue;
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(u.GetLeftPart(UriPartial.Path))));
            while (tracks.ContainsKey(id)) id += "-";
            tracks.Add(id,t);
            candidates.Add(prior?.GetValueOrDefault(id) ?? new PlayerCandidate(key,adapter.ProviderId,id,CandidateFormat.Hls,0));
        }
        var ready = PlayerRegistry.Eligible(candidates,key,DateTimeOffset.UtcNow);
        // Allow a new explicit playback attempt even when every source was recently offline.
        var order = ready.Length > 0 ? ready : candidates.OrderBy(c=>c.RetryAfter).ToArray();
        string error = "Ingen kompatibel HLS-kilde.";
        foreach (var c in order)
        {
            ct.ThrowIfCancellationRequested();
            var media = await adapter.ResolveAsync(c,ct);
            if (media == null || !media.IsCurrent(DateTimeOffset.UtcNow)) continue;
            var track = tracks[c.PlayerId];
            try
            {
                var playlist = await verify(track,ct);
                ct.ThrowIfCancellationRequested();
                Save(PlayerRegistry.Success(c,DateTimeOffset.UtcNow));
                return (track,playlist);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or FormatException or InvalidOperationException)
            {
                error = ex is HttpRequestException h && h.StatusCode.HasValue
                    ? "HTTP " + (int)h.StatusCode.Value : ex.GetType().Name;
                Save(PlayerRegistry.Failure(c,DateTimeOffset.UtcNow));
                if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }) break;
            }
        }
        throw new InvalidDataException("HLS-kontrol · " + error);
    }

    private void Save(PlayerCandidate c)
    {
        try { store?.Upsert(c); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
