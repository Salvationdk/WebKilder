using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WebKilder;

internal sealed class PlayerRegistryStore
{
    private readonly string path;
    private readonly object gate = new();
    private PlayerCandidate[] entries;

    internal PlayerRegistryStore(string path)
    {
        this.path = Path.GetFullPath(path);
        entries = File.Exists(this.path)
            ? JsonSerializer.Deserialize<PlayerCandidate[]>(File.ReadAllText(this.path))
                ?? throw new InvalidDataException("Afspillerregister mangler data.")
            : Array.Empty<PlayerCandidate>();
    }

    internal PlayerCandidate[] Eligible(string mediaId, DateTimeOffset now)
    {
        lock (gate) return PlayerRegistry.Eligible(entries, mediaId, now);
    }

    internal PlayerCandidate[] AllFor(string key)
    {
        lock (gate) return entries.Where(c => c.MediaId == key).ToArray();
    }

    internal void Upsert(PlayerCandidate candidate)
    {
        lock (gate)
        {
            var next = entries.Where(c => !(c.MediaId == candidate.MediaId &&
                c.ProviderId == candidate.ProviderId && c.PlayerId == candidate.PlayerId))
                .Append(candidate).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next));
                File.Move(temp, path, overwrite: true);
                entries = next;
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
