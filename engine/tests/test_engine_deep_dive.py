"""Deep-dive run 9: engine server, stream choice. Runs without GPU/models: the pipeline module is stubbed.
Run from engine/:  python -m pytest -q tests"""
from __future__ import annotations
import importlib, io, os, shutil, subprocess, sys, types
from pathlib import Path
import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))


def _server(monkeypatch, tmp_path, key: str | None):
    stub = types.ModuleType("asubz_engine.pipeline")
    class Cancelled(Exception): pass
    stub.Cancelled = Cancelled
    stub.process = lambda path, targets, on_stage, cancel: {"language": "en", "srt": {"en": "1\n00:00:00,000 --> 00:00:01,000\nHi\n"}, "cues": {"en": 1}}
    monkeypatch.setitem(sys.modules, "asubz_engine.pipeline", stub)
    monkeypatch.setenv("ASUBZ_WORKDIR", str(tmp_path))
    if key is None: monkeypatch.delenv("ASUBZ_API_KEY", raising=False)
    else: monkeypatch.setenv("ASUBZ_API_KEY", key)
    sys.modules.pop("asubz_engine.server", None)
    import asubz_engine
    monkeypatch.setattr(asubz_engine, "pipeline", stub, raising=False)
    return importlib.import_module("asubz_engine.server")


def test_key_from_env_with_trailing_newline_still_works(monkeypatch, tmp_path):
    from fastapi.testclient import TestClient
    srv = _server(monkeypatch, tmp_path, "s3cret\n")
    c = TestClient(srv.app)
    assert c.get("/v1/health", headers={"X-Api-Key": "s3cret"}).json()["key_ok"] is True
    assert c.get("/v1/health", headers={"X-Api-Key": "wrong"}).json()["key_ok"] is False
    assert c.get("/v1/jobs/nope", headers={"X-Api-Key": "wrong"}).status_code == 401
    assert c.get("/v1/jobs/nope").status_code == 401
    assert c.get("/v1/jobs/nope", headers={"X-Api-Key": "s3cret"}).status_code == 404


def test_no_key_configured_accepts_everyone(monkeypatch, tmp_path):
    from fastapi.testclient import TestClient
    srv = _server(monkeypatch, tmp_path, None)
    assert TestClient(srv.app).get("/v1/health").json()["key_ok"] is True


def test_failed_upload_leaves_no_partial_file(monkeypatch, tmp_path):
    srv = _server(monkeypatch, tmp_path, None)

    class Broken(io.RawIOBase):
        def readable(self): return True
        def readinto(self, b):
            raise ConnectionResetError("client went away")

    class Upload:   # the part of UploadFile that _save_upload uses
        file = io.BufferedReader(Broken())

    dst = Path(srv.WORK) / "partial.flac"
    with pytest.raises(ConnectionResetError):
        srv._save_upload(Upload(), dst)
    assert not dst.exists()


def test_language_tags_match_their_two_letter_codes():
    from asubz_engine.audio import _lang, pick_stream, AudioStream
    assert _lang("eng") == "en" and _lang("en-US") == "en" and _lang("spa") == "es" and _lang("es-419") == "es"
    assert _lang("swe") == "sv" and _lang("und") is None and _lang(None) is None
    dub = AudioStream(1, "ac3", 6, "ger", "", True, False, None)
    orig = AudioStream(2, "ac3", 6, "spa", "", False, False, None)
    assert pick_stream([dub, orig], "es").index == 2   # was the German dub: 'spa'[:2] == 'sp' never matched 'es'


@pytest.mark.skipif(shutil.which("ffmpeg") is None or shutil.which("ffprobe") is None, reason="needs ffmpeg")
def test_to_wav16k_uses_the_picked_stream_not_ffmpegs_default(tmp_path, monkeypatch):
    """ffmpeg alone picks the stream with the most channels (here a 5.1 commentary); the dialogue track must win."""
    if not _imports_ok():   # GPU dependencies missing: stub the modules pipeline imports, to_wav16k doesn't use them
        for name, attrs in {"asubz_engine.transcribe": {}, "asubz_engine.translate": {"translate_cues": None, "unload": None}}.items():
            m = types.ModuleType(name); m.__dict__.update(attrs); monkeypatch.setitem(sys.modules, name, m)
    sys.modules.pop("asubz_engine.pipeline", None)
    pipeline = importlib.import_module("asubz_engine.pipeline")
    src = tmp_path / "two.mka"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=f=300:d=2", "-f", "lavfi", "-i", "anullsrc=cl=5.1:d=2",
                    "-map", "0:a", "-map", "1:a", "-metadata:s:a:1", "title=Director's commentary",
                    "-disposition:a:0", "0", "-disposition:a:1", "default", "-t", "2", str(src)], check=True)
    out = pipeline.to_wav16k(src, tmp_path / "a.wav")
    import wave, array
    with wave.open(str(out)) as w: pcm = array.array("h", w.readframes(w.getnframes()))
    assert max(abs(x) for x in pcm) > 1000   # the tone, not the silent commentary


def _imports_ok() -> bool:
    try:
        import faster_whisper  # noqa: F401
        return True
    except Exception:
        return False


def test_leftover_uploads_are_removed_when_the_engine_starts(monkeypatch, tmp_path):
    """Run 64: an engine stopped with jobs waiting left their uploads (a film's audio each) in the work folder forever."""
    work = tmp_path / "asubz-jobs"; work.mkdir()
    old = work / ("a" * 32 + ".flac"); old.write_bytes(b"x")
    fresh = work / ("b" * 32 + ".flac"); fresh.write_bytes(b"x")   # could be another engine's job in progress
    mine = work / "notes.txt"; mine.write_bytes(b"x")                # not an upload: left alone
    t = os.path.getmtime(old) - 2 * 3600
    os.utime(old, (t, t)); os.utime(mine, (t, t))
    _server(monkeypatch, tmp_path, None)
    assert not old.exists() and fresh.exists() and mine.exists()


def test_a_lone_comma_asks_for_no_translations(monkeypatch, tmp_path):
    """Run 155: the plugin sends "," when only English is wanted; an empty field would mean the default sv,es."""
    from fastapi.testclient import TestClient
    srv = _server(monkeypatch, tmp_path, None)
    seen = []
    monkeypatch.setattr(srv.q, "put", lambda jid: seen.append(srv.jobs[jid]["targets"]))   # keep the worker out of it
    c = TestClient(srv.app)
    for field in (",", "sv,es", ""):
        assert c.post("/v1/jobs", files={"file": ("a.flac", b"x")}, data={"targets": field}).status_code == 200
    assert seen == [(), ("sv", "es"), ("sv", "es")]


def test_a_job_that_raises_systemexit_fails_and_the_worker_goes_on(monkeypatch, tmp_path):
    # run 200: the one worker thread ended on a BaseException, leaving every later job queued forever
    import time
    from fastapi.testclient import TestClient
    srv = _server(monkeypatch, tmp_path, None)
    calls = []
    def process(path, targets, on_stage, cancel):
        calls.append(path)
        if len(calls) == 1: raise SystemExit("cuda gave up")
        return {"language": "en", "srt": {"en": "x"}, "cues": {"en": 1}}
    monkeypatch.setattr(srv.pipeline, "process", process)
    c = TestClient(srv.app)
    ids = [c.post("/v1/jobs", files={"file": ("a.flac", b"x")}, data={"targets": "sv"}).json()["id"] for _ in range(2)]
    def wait(i):
        for _ in range(200):
            st = c.get(f"/v1/jobs/{i}").json()["status"]
            if st not in ("queued", "running"): return st
            time.sleep(0.02)
        return st
    assert wait(ids[0]) == "failed"
    assert wait(ids[1]) == "done"
    assert c.get("/v1/health").status_code == 200


def test_health_says_503_when_the_worker_has_stopped(monkeypatch, tmp_path):
    from fastapi.testclient import TestClient
    srv = _server(monkeypatch, tmp_path, None)
    class Dead:
        def is_alive(self): return False
    monkeypatch.setattr(srv, "WORKER", Dead())
    assert TestClient(srv.app).get("/v1/health").status_code == 503


def test_upload_extension_is_plain_letters_and_digits(monkeypatch, tmp_path):
    # run 320: "a.srt:x" wrote an NTFS alternate data stream on Windows and left an empty file
    srv = _server(monkeypatch, tmp_path, None)
    assert srv._suffix("Film.en.srt") == ".srt"
    assert srv._suffix("audio.FLAC") == ".FLAC"
    assert srv._suffix("a.srt:x") == ""
    assert srv._suffix("a.s r t") == ""
    assert srv._suffix("noext") == ""
    assert srv._suffix(None) == ""
    assert srv._suffix("a.verylongext") == ""
