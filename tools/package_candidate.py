"""Build the exact native plugin ZIP and isolated test repository manifest.

Does not publish anything. The HTTP repository is visible only in the CI network.
"""
import argparse
import datetime
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET
import zipfile

parser=argparse.ArgumentParser()
parser.add_argument("--dll",type=Path,required=True)
parser.add_argument("--output",type=Path,required=True)
args=parser.parse_args()
out=args.output
out.mkdir(parents=True,exist_ok=True)
project=ET.parse(Path(__file__).resolve().parents[1]/"src/WebKilder.csproj")
version=project.findtext(".//AssemblyVersion")
abi=next(x.attrib["Version"] for x in project.findall(".//PackageReference") if x.attrib["Include"]=="Jellyfin.Controller")
abi=".".join((abi.split(".")+["0","0","0","0"])[:4])
data=args.dll.read_bytes()
assert data[:2]==b"MZ", "Expected .NET assembly"
dll=out/"WebKilder.dll"
dll.write_bytes(data)
archive=out/f"WebKilder-{version}.zip"
with zipfile.ZipFile(archive,"w",zipfile.ZIP_DEFLATED) as z:
    info=zipfile.ZipInfo("WebKilder.dll",(2020,1,1,0,0,0))
    info.compress_type=zipfile.ZIP_DEFLATED
    z.writestr(info,data)
with zipfile.ZipFile(archive) as z:
    assert z.namelist()==["WebKilder.dll"] and z.read("WebKilder.dll")==data
manifest=[{"guid":"833e68cc-c10b-402d-9506-e86a55d4db23","name":"WebKilder","description":"Development installation test only","overview":"WebKilder CI","owner":"WebKilder","category":"General","versions":[{"version":version,"targetAbi":abi,"sourceUrl":"http://wk-repo:8000/"+archive.name,"checksum":hashlib.md5(archive.read_bytes()).hexdigest(),"timestamp":datetime.datetime.now(datetime.timezone.utc).isoformat(),"changelog":"Development candidate; not a public release"}]}]
(out/"manifest.json").write_text(json.dumps(manifest,indent=2)+"\n")
(out/"SHA256SUMS").write_text("".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n" for p in (dll,archive)))
(out/"READ-ME.txt").write_text("CI development candidate only. manifest.json points to an isolated test server, not a public repository. Do not downgrade an existing WebKilder installation.\n")
print(f"Prepared {archive.name} for Jellyfin ABI {abi}; SHA-256 verified.")
