"""Tests for the release scripts. Run from the repository root: python -m pytest -q scripts/tests"""
from __future__ import annotations
import hashlib, json, subprocess, sys, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PACKAGE = ROOT / "scripts" / "package_plugin.py"
MANIFEST = ROOT / "scripts" / "update_manifest.py"
META = json.loads((ROOT / "plugin" / "Asubz.Plugin" / "meta.json").read_text(encoding="utf-8"))


def _run(script, *args):
    return subprocess.run([sys.executable, "-I", str(script), *map(str, args)], capture_output=True, text=True)


def _fake_build(tmp: Path) -> Path:
    out = tmp / "out"
    for f in META["assemblies"]:
        (out / f).parent.mkdir(parents=True, exist_ok=True); (out / f).write_bytes(b"dll " + f.encode())
    for rid, lib in {"linux-x64": "libonnxruntime.so", "linux-arm64": "libonnxruntime.so", "win-x64": "onnxruntime.dll",
                     "osx-arm64": "libonnxruntime.dylib"}.items():
        p = out / "runtimes" / rid / "native" / lib; p.parent.mkdir(parents=True, exist_ok=True); p.write_bytes(rid.encode())
    return out


def test_package_contains_exactly_what_jellyfin_needs(tmp_path):
    out = _fake_build(tmp_path)
    z = tmp_path / "a.zip"
    r = _run(PACKAGE, "--build-dir", out, "--version", "9.8.7.6", "--zip", z, "--meta-out", tmp_path / "meta.json")
    assert r.returncode == 0, r.stderr
    names = set(zipfile.ZipFile(z).namelist())
    assert set(META["assemblies"]) <= names and "meta.json" in names and "THIRD_PARTY_NOTICES.md" in names
    # native libraries ship as <lib>.native (NativeLoader.PackagedSuffix) so Jellyfin's *.dll scan never loads them
    assert "runtimes/linux-x64/native/libonnxruntime.so.native" in names
    assert "runtimes/win-x64/native/onnxruntime.dll.native" in names
    assert {n for n in names if n.lower().endswith(".dll")} == set(META["assemblies"])
    meta = json.loads(zipfile.ZipFile(z).read("meta.json"))
    assert meta["version"] == "9.8.7.6" and meta == json.loads((tmp_path / "meta.json").read_text(encoding="utf-8"))


def test_package_ships_the_licence_texts_of_what_it_redistributes(tmp_path):
    z = tmp_path / "a.zip"
    assert _run(PACKAGE, "--build-dir", _fake_build(tmp_path), "--version", "1.0.0.0", "--zip", z).returncode == 0
    names = set(zipfile.ZipFile(z).namelist())
    assert "LICENSE" in names
    lic = {n for n in names if n.startswith("licenses/")}
    for dll in META["assemblies"]:
        if dll == "Asubz.Plugin.dll": continue
        stem = {"Microsoft.ML.OnnxRuntime.dll": "onnxruntime"}.get(dll, dll.removesuffix(".dll"))
        assert f"licenses/{stem}-LICENSE.txt" in lic, dll   # a new dependency needs its licence in licenses/
    assert {"licenses/silero-vad-LICENSE.txt", "licenses/onnx-asr-LICENSE.txt"} <= lic   # bundled .onnx assets
    for n in lic:
        assert len(zipfile.ZipFile(z).read(n)) > 500


def test_package_refuses_when_a_listed_assembly_is_missing(tmp_path):
    out = _fake_build(tmp_path)
    (out / META["assemblies"][-1]).unlink()
    r = _run(PACKAGE, "--build-dir", out, "--version", "1.0.0.0", "--zip", tmp_path / "a.zip")
    assert r.returncode != 0 and META["assemblies"][-1] in (r.stderr + r.stdout)


def test_package_refuses_a_malformed_version(tmp_path):
    r = _run(PACKAGE, "--build-dir", _fake_build(tmp_path), "--version", "0.5", "--zip", tmp_path / "a.zip")
    assert r.returncode != 0


def test_manifest_entry_replaces_same_version_and_stays_sorted(tmp_path):
    z = tmp_path / "a.zip"; z.write_bytes(b"zip bytes")
    m = tmp_path / "manifest.json"
    meta = tmp_path / "meta.json"; meta.write_text(json.dumps(META), encoding="utf-8")
    for v, log in [("0.4.0.0", "old"), ("0.10.0.0", "ten"), ("0.5.0.0", "first"), ("0.5.0.0", "again")]:
        r = _run(MANIFEST, "--zip", z, "--version", v, "--url", f"https://example.invalid/{v}.zip", "--changelog", log,
                 "--manifest", m, "--meta", meta)
        assert r.returncode == 0, r.stderr
    plugin = json.loads(m.read_text(encoding="utf-8"))[0]
    assert [v["version"] for v in plugin["versions"]] == ["0.10.0.0", "0.5.0.0", "0.4.0.0"]   # numeric, not text order
    five = plugin["versions"][1]
    assert five["changelog"] == "again" and five["checksum"] == hashlib.md5(b"zip bytes").hexdigest()
    assert five["targetAbi"] == META["targetAbi"]
