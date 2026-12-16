"""Install smoke test against an isolated Jellyfin 12.4 instance. No NAS access."""
import http.client, json, os, secrets, time, urllib.request, urllib.error, urllib.parse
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
    request("/WebKilder/Run/PlaybackTest",{},method="POST")
    def test_published():
        d=lower(request("/WebKilder/Dashboard"))
        result=lower(d["playback"])
        if not lower(d["snapshot"])["running"] and result.get("teststage",0)>=1:
            return d
        return None
    d=wait(test_published,"plugin-created authorized test STRM",120)
    film=lower(d["folders"])["film"]
    params=urllib.parse.urlencode({"name":"WK CI movies","collectionType":"movies","paths":film,"refreshLibrary":"true"})
    request("/Library/VirtualFolders?"+params,{},method="POST")
    def movie():
        q=urllib.parse.urlencode({"Recursive":"true","IncludeItemTypes":"Movie","Fields":"Path","SearchTerm":"WebKilder test"})
        rows=lower(request("/Items?"+q))["items"]
        return next((lower(x) for x in rows if "webkilder test - big buck bunny" in str(lower(x).get("path","")).lower()),None)
    item=wait(movie,"Jellyfin indexes test STRM",180)
    print("PASS: plugin creates test STRM and Jellyfin indexes it",flush=True)
    req=urllib.request.Request(BASE+"/Videos/"+item["id"]+"/stream?static=true",headers={"Authorization":AUTH+f', Token="{token}"',"Range":"bytes=0-65535"})
    with urllib.request.urlopen(req,timeout=30) as resp:
        assert resp.status in (200,206)
        data=resp.read(65536)
    assert len(data)>1024 and b"ftyp" in data[:128],"Expected MP4 header"
    print("PASS: Jellyfin stream endpoint returned MP4 bytes (not a client playback test)",flush=True)
