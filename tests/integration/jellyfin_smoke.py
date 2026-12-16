"""Install smoke test against an isolated Jellyfin 12.4 instance. No NAS access."""
import http.client, json, os, secrets, time, urllib.request, urllib.error, urllib.parse, subprocess, tempfile, hashlib
BASE = os.environ.get("JELLYFIN_TEST_URL", "http://127.0.0.1:18096")
PLUGIN = "833e68cc-c10b-402d-9506-e86a55d4db23"
AUTH = 'MediaBrowser Client="WebKilder CI", Device="Linux runner", DeviceId="wk-ci", Version="1.0"'
token = None

def request(path, data=None, method=None, raw=False):
    headers={"Authorization": AUTH + (f', Token="{token}"' if token else "")}
    if data is not None:
        headers["Content-Type"]="application/json"
        data=json.dumps(data).encode()
    req=urllib.request.Request(BASE+path, data, headers, method=method)
    try:
        with urllib.request.urlopen(req,timeout=20) as res:
            blob=res.read()
            return blob if raw else json.loads(blob) if blob else None
    except urllib.error.HTTPError as ex:
        raise RuntimeError(f"{method or ('POST' if data is not None else 'GET')} {path}: HTTP {ex.code}") from None

def wait(fn, label, timeout=180):
    stop=time.monotonic()+timeout
    last=None
    while time.monotonic()<stop:
        try:
            result=fn()
            if result: return result
        except (RuntimeError, OSError, http.client.HTTPException, ValueError) as ex: last=ex
        time.sleep(2)
    raise RuntimeError(f"Timeout: {label}; last={last}")

def lower(d): return {k.lower():v for k,v in d.items()}

info=wait(lambda: request("/System/Info/Public"),"server startup")
assert str(lower(info)["version"]).startswith("12.4"),info
print("PASS: running Jellyfin",lower(info)["version"],flush=True)
# Fresh, disposable setup only. Abort instead of touching an existing configured server.
assert lower(info).get("startupwizardcompleted") is False,"Not a fresh test server"
name="wk-ci-admin"; password=secrets.token_urlsafe(27)
wait(lambda: request("/Startup/User"),"startup wizard ready",120)
request("/Startup/User",{"Name":name,"Password":password})
request("/Startup/Complete",{},method="POST")
login=wait(lambda: request("/Users/AuthenticateByName",{"Username":name,"Pw":password}),"local admin login",60)
token=lower(login)["accesstoken"]
assert token
if os.environ.get("WEBKILDER_TRY_REPOSITORY")=="1":
    manifest="http://wk-repo:8000/manifest.json"
    assert not any(str(lower(x).get("id","")).replace("-","")==PLUGIN.replace("-","") for x in request("/Plugins"))
    request("/Repositories",[{"Name":"WebKilder CI only","Url":manifest,"Enabled":True}])
    package=lower(request("/Packages/WebKilder?assemblyGuid="+PLUGIN))
    assert package["name"]=="WebKilder",package
    assert any(lower(v)["version"]=="0.8.1.0" for v in package["versions"]),package
    print("PASS: Jellyfin discovers WebKilder in native plugin repository",flush=True)
    q=urllib.parse.urlencode({"assemblyGuid":PLUGIN,"version":"0.8.1.0","repositoryUrl":manifest})
    request("/Packages/Installed/WebKilder?"+q,method="POST")
    print("PASS: Jellyfin native package installer accepts WebKilder archive",flush=True)
    subprocess.run(["docker","restart","wk-jellyfin-ci"],check=True,timeout=60)
    wait(lambda: request("/System/Info/Public"),"Jellyfin restart",120)
    wait(lambda: request("/Plugins"),"authenticated API after restart",120)
def installed_plugin():
    plugins=[lower(p) for p in request("/Plugins")]
    expected=PLUGIN.replace("-","")
    matched=next((p for p in plugins if str(p.get("id","")).replace("-","").lower()==expected),None)
    if matched is None:
        raise RuntimeError("Plugin not listed; installed names/ids: "+str([(p.get("name"),p.get("id")) for p in plugins]))
    return matched
plugin=wait(installed_plugin,"WebKilder in installed plugin list",45)
assert plugin["name"]=="WebKilder",plugin
assert str(plugin["version"])=="0.8.1.0",plugin
assert plugin.get("status","").lower()=="active",plugin
print("PASS: WebKilder plugin active in Jellyfin",flush=True)
version=lower(request("/WebKilder/Version"))
assert version["version"]=="0.8.1.0"
dashboard=lower(request("/WebKilder/Dashboard"))
assert {"snapshot","workers","playback","folders"}<=dashboard.keys()
assert len(dashboard["folders"])==3
print("PASS: native plugin version and dashboard endpoints",flush=True)
config=lower(request("/Plugins/"+PLUGIN+"/Configuration"))
assert config["enabled"] is False
assert {"filmworkersperprovider","seriesworkersperprovider","workersperhost"}<=config.keys()
print("PASS: plugin settings and worker configuration",flush=True)
html=request("/web/ConfigurationPage?name=WebKilder",raw=True)
assert b"wkIndexRefresh" in html and b"wkPlaybackTest" in html
js=request("/web/ConfigurationPage?name=webkilder-081.js",raw=True)
assert b"indexRead" in js and b"IndexRefresh" in js
print("PASS: native UI resources served by Jellyfin",flush=True)
tasks=request("/ScheduledTasks")
keys={lower(t)["key"] for t in tasks}
assert {"WebKilderSync","WebKilderCatalog","WebKilderImportMissing"}<=keys
print("PASS: native scheduled tasks registered",flush=True)
request("/WebKilder/Run/LibraryAudit",{},method="POST")
def audit_done():
    d=lower(request("/WebKilder/Dashboard"))
    rows=[lower(a) for a in d.get("audit",[])]
    if not lower(d["snapshot"])["running"] and len(rows)==3:
        assert all(r["exists"] and r["writable"] is True and not r["error"] for r in rows),rows
        return rows
    return None
wait(audit_done,"plugin folder write audit",90)
print("PASS: plugin checks all three folders writable in isolated Jellyfin",flush=True)
# Optional live test is isolated from build and install verification. The plugin
# uses a public Blender Foundation test movie; origin availability is not guaranteed.
if os.environ.get("WEBKILDER_TRY_PLAYBACK")=="1":
    film=lower(dashboard["folders"])["film"]
    params=urllib.parse.urlencode({"name":"WK CI movies","collectionType":"movies","paths":film,"refreshLibrary":"true"})
    request("/Library/VirtualFolders?"+params,{"LibraryOptions":{"EnableRealtimeMonitor":False,"EnableInternetProviders":False,"MetadataDownloaders":{},"ImageFetchers":{}}},method="POST")
    # Register the film library first so the plugin's own scan is responsible for indexing.
    subprocess.run(["curl","-sS","--max-time","25","--range","0-65535","-o","/dev/null",
                    "-w","Test media origin: HTTP %{http_code}, %{content_type}, %{size_download} bytes\n",
                    "https://storage.googleapis.com/gtv-videos-bucket/sample/BigBuckBunny.mp4"],timeout=30,check=False)
    request("/WebKilder/Run/PlaybackTest",{},method="POST")
    def test_published():
        d=lower(request("/WebKilder/Dashboard"))
        result=lower(d["playback"])
        snap=lower(d["snapshot"])
        if not snap["running"] and result.get("teststage",0)>=1:
            return d
        if not snap["running"] and snap.get("mode")=="Test Jellyfin-afspilningskæden" and snap.get("failed",0)>0:
            raise AssertionError("Playback test failed: "+str(snap.get("message"))+"; "+str(result.get("testdetail")))
        return None
    d=wait(test_published,"plugin-created authorized test STRM",120)
    print("PASS: plugin publishes authorized test STRM",flush=True)
    def movie():
        q=urllib.parse.urlencode({"Recursive":"true","IncludeItemTypes":"Movie","Fields":"Path","SearchTerm":"WebKilder test"})
        rows=lower(request("/Items?"+q))["items"]
        return next((lower(x) for x in rows if "webkilder test - big buck bunny" in str(lower(x).get("path","")).lower()),None)
    item=wait(movie,"Jellyfin indexes test STRM",180)
    print("PASS: plugin creates test STRM and Jellyfin indexes it",flush=True)
    playback=lower(request("/Items/"+item["id"]+"/PlaybackInfo"))
    assert playback.get("mediasources"),playback
    print("PASS: Jellyfin recognizes playable media source",flush=True)
    stream=BASE+"/Videos/"+item["id"]+"/stream.mp4?static=true"
    # Do not forward the disposable Jellyfin token to a redirected media origin.
    class MediaRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            target=urllib.parse.urlsplit(newurl)
            if target.scheme!="https" or target.hostname!="storage.googleapis.com":
                raise RuntimeError("Unexpected media redirect")
            return urllib.request.Request(newurl)
    opener=urllib.request.build_opener(MediaRedirect())
    req=urllib.request.Request(stream,headers={"Authorization":AUTH+f', Token="{token}"'})
    with tempfile.NamedTemporaryFile(suffix=".mp4") as media:
        with opener.open(req,timeout=40) as resp:
            assert resp.status in (200,206)
            redirected=resp.geturl()!=stream
            data=resp.read(65536)
            assert len(data)>1024 and b"ftyp" in data[:128],"Expected MP4 header"
            media.write(data)
            total=len(data)
            while chunk:=resp.read(1024*1024):
                total+=len(chunk)
                assert total<=256*1024*1024,"Test media exceeded size limit"
                media.write(chunk)
        media.flush()
        print("PASS: Jellyfin playback endpoint delivered MP4"+(" via origin redirect" if redirected else ""),flush=True)
        # Compare byte-for-byte to the authorized source. Distinguish upstream corruption
        # from a broken Jellyfin stream, before attempting strict A/V decoding.
        origin="https://storage.googleapis.com/gtv-videos-bucket/sample/BigBuckBunny.mp4"
        digest=hashlib.sha256()
        original_size=0
        with opener.open(origin,timeout=40) as source:
            while chunk:=source.read(1024*1024):
                original_size+=len(chunk)
                assert original_size<=256*1024*1024,"Original exceeded size limit"
                digest.update(chunk)
        media.seek(0)
        identical=original_size==total and digest.digest()==hashlib.file_digest(media,"sha256").digest()
        print(f"Source bytes: {original_size}; Jellyfin bytes: {total}; HTTP-identical: {identical}",flush=True)
        assert identical,"Jellyfin stream differs from the original MP4"
        print("PASS: Jellyfin delivers source MP4 byte-for-byte",flush=True)
        duration=float(subprocess.check_output(["ffprobe","-v","error","-show_entries","format=duration","-of","default=nw=1:nk=1",media.name],timeout=20))
        assert duration>=12,f"Test media duration is only {duration}s"
        subprocess.run(["ffmpeg","-nostdin","-hide_banner","-loglevel","error","-xerror",
                        "-i",media.name,"-t","12","-map","0:v:0","-map","0:a:0","-f","null","-"],
                       check=True,timeout=60)
    print("PASS: ffmpeg decodes 12 seconds of video and audio from Jellyfin playback URL",flush=True)
