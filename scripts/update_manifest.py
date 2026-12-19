"""Add (or replace) one plugin version in the Jellyfin repository manifest.

Usage: python scripts/update_manifest.py --zip dist/asubz_0.3.0.0.zip --version 0.3.0.0 \
           --url https://github.com/Capish85/asubz/releases/download/v0.3.0.0/asubz_0.3.0.0.zip \
           --changelog "text" [--manifest manifest.json]
Jellyfin verifies the MD5 checksum of the downloaded zip, and only offers versions whose targetAbi <= server version.
"""
import argparse, hashlib, json, re
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
META = ROOT / "plugin" / "Asubz.Plugin" / "meta.json"

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--zip", required=True); ap.add_argument("--version", required=True)
    ap.add_argument("--url", required=True); ap.add_argument("--changelog", default="")
    ap.add_argument("--manifest", default=str(ROOT / "manifest.json"))
    ap.add_argument("--meta", default=str(META), help="meta.json of the packaged zip (defaults to the source tree's)")
    a = ap.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", a.version):
        raise SystemExit("version must look like 1.2.3.4")
    meta = json.loads(Path(a.meta).read_text(encoding="utf-8"))
    md5 = hashlib.md5(Path(a.zip).read_bytes()).hexdigest()
    mpath = Path(a.manifest)
    manifest = json.loads(mpath.read_text(encoding="utf-8")) if mpath.exists() and mpath.read_text(encoding="utf-8").strip() else []
    plugin = next((p for p in manifest if p["guid"] == meta["guid"]), None)
    if plugin is None:
        plugin = {"guid": meta["guid"], "versions": []}; manifest.append(plugin)
    plugin.update({k: meta[k] for k in ("name", "description", "overview", "owner", "category")})
    entry = {
        "version": a.version,
        "changelog": a.changelog,
        "targetAbi": meta["targetAbi"],
        "sourceUrl": a.url,
        "checksum": md5,
        "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }
    plugin["versions"] = [entry] + [v for v in plugin["versions"] if v["version"] != a.version]
    plugin["versions"].sort(key=lambda v: tuple(int(x) for x in v["version"].split(".")), reverse=True)
    mpath.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"manifest: {plugin['name']} {a.version} md5={md5}")

if __name__ == "__main__":
    main()
