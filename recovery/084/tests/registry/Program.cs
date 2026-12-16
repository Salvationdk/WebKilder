using WebKilder;
var now = DateTimeOffset.UtcNow;
var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "players.json");
try {
    var a = new PlayerCandidate("film-1", "fixture", "a", CandidateFormat.Hls, 1);
    var b = new PlayerCandidate("film-1", "fixture", "b", CandidateFormat.Mp4, 2);
    var store = new PlayerRegistryStore(path);
    store.Upsert(a); store.Upsert(b);
    void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
    Check(store.Eligible("film-1", now).Length == 2, "two candidates");
    Check(store.Eligible("film-1", now)[0] == a, "priority");
    store.Upsert(PlayerRegistry.Failure(a, now));
    store = new PlayerRegistryStore(path);
    Check(store.Eligible("film-1", now).Single() == b, "restart and fallback");
    Check(store.Eligible("film-1", now.AddSeconds(31)).Length == 2, "retry expiry");
    store.Upsert(PlayerRegistry.Success(a, now));
    store = new PlayerRegistryStore(path);
    Check(store.Eligible("film-1", now).Length == 2, "upsert without duplicates");
    Check(store.Eligible("film-1", now)[0].LastSuccess == now, "success persisted");
    Check(store.Eligible("other", now).Length == 0, "media isolation");
} finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
