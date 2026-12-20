"""Build the Jellyfin plugin zip from a `dotnet build -o <out>` folder.

Usage: python scripts/package_plugin.py --build-dir out --version 0.4.0.0 --zip asubz_0.4.0.0.zip [--meta-out pkg_meta.json]
The zip holds the managed dlls listed in meta.json, ONNX Runtime native libraries for the platforms Jellyfin runs on
(as <lib>.native, so Jellyfin never mistakes them for .NET assemblies), meta.json, notices and licence texts.
"""
import argparse, json, re, zipfile
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NATIVE = {
    "linux-x64": "libonnxruntime.so",
    "linux-arm64": "libonnxruntime.so",
    "win-x64": "onnxruntime.dll",
    "osx-arm64": "libonnxruntime.dylib",
}

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--build-dir", required=True); ap.add_argument("--version", required=True)
    ap.add_argument("--zip", required=True); ap.add_argument("--meta-out")
    a = ap.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", a.version):   # same rule as update_manifest.py and Jellyfin's 4-part versions
        raise SystemExit("version must look like 1.2.3.4")
    out = Path(a.build_dir)
    meta = json.loads((ROOT / "plugin" / "Asubz.Plugin" / "meta.json").read_text(encoding="utf-8"))
    meta["version"] = a.version
    meta["timestamp"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    # meta.json's assemblies list is the managed part of the zip (Jellyfin loads exactly those)
    files = [(out / f, f) for f in meta["assemblies"]]
    # native libraries get a ".native" suffix: when Jellyfin loses meta.json's assemblies list (it rewrites meta.json
    # itself, and on Windows old version folders it cannot delete confuse it) it loads every *.dll in the folder as .NET
    # code, and the native onnxruntime.dll then disables the plugin ("Bad IL format"). NativeLoader looks for this name.
    files += [(out / "runtimes" / rid / "native" / lib, f"runtimes/{rid}/native/{lib}.native") for rid, lib in NATIVE.items()]
    files.append((ROOT / "THIRD_PARTY_NOTICES.md", "THIRD_PARTY_NOTICES.md"))
    files.append((ROOT / "LICENSE", "LICENSE"))
    # the MIT/Apache licences of everything shipped require their text to travel with the binaries
    files += [(p, f"licenses/{p.name}") for p in sorted((ROOT / "licenses").glob("*.txt"))]
    stray = [n for _, n in files if n.lower().endswith(".dll") and n not in meta["assemblies"]]
    if stray:   # Jellyfin would try to load these as .NET assemblies if meta.json's list is ever lost
        raise SystemExit("dlls in the zip that meta.json does not list:\n  " + "\n  ".join(stray))
    missing = [str(p) for p, _ in files if not p.exists()]
    if missing:
        raise SystemExit("missing build outputs:\n  " + "\n  ".join(missing))
    with zipfile.ZipFile(a.zip, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for p, name in files:
            info = zipfile.ZipInfo(name, date_time=(2020, 1, 1, 0, 0, 0))   # stable bytes for the same inputs
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            z.writestr(info, p.read_bytes())
        info = zipfile.ZipInfo("meta.json", date_time=(2020, 1, 1, 0, 0, 0)); info.compress_type = zipfile.ZIP_DEFLATED
        z.writestr(info, json.dumps(meta, indent=2) + "\n")
    if a.meta_out:
        Path(a.meta_out).write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
    print(f"{a.zip}: {Path(a.zip).stat().st_size / 1e6:.1f} MB, {len(files) + 1} files")

if __name__ == "__main__":
    main()
