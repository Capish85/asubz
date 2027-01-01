"""Asubz engine HTTP API. One GPU job at a time (queue). Run: uvicorn asubz_engine.server:app --host 0.0.0.0 --port 8765

POST   /v1/jobs            multipart: file=<audio, or a video's English .srt: only translated>, targets=sv,es  -> {id}
GET    /v1/jobs/{id}       -> {status, stage, progress, language, cues, error}
GET    /v1/jobs/{id}/srt/{lang}   -> subtitle text (when status=done)
DELETE /v1/jobs/{id}       cancel/forget
GET    /v1/health
Optional auth: set ASUBZ_API_KEY and send header X-Api-Key.
"""
from __future__ import annotations
import hmac, os, queue, re, shutil, tempfile, threading, time, uuid, traceback
from pathlib import Path
from fastapi import FastAPI, File, Form, Header, HTTPException, UploadFile
from fastapi.responses import PlainTextResponse
from starlette.concurrency import run_in_threadpool
from . import pipeline

app = FastAPI(title="Asubz engine")
WORK = Path(os.environ.get("ASUBZ_WORKDIR", tempfile.gettempdir())) / "asubz-jobs"; WORK.mkdir(parents=True, exist_ok=True)
KEY = (os.environ.get("ASUBZ_API_KEY") or "").strip() or None   # a stray newline in a .env file must not lock everyone out
VALID = {"sv", "es", "no", "da", "fi", "de", "fr", "nl", "it"}
jobs: dict[str, dict] = {}
q: "queue.Queue[str]" = queue.Queue()
lock = threading.Lock()

def _key_ok(x_api_key: str | None) -> bool:
    """Constant-time comparison, so the key can't be guessed byte by byte from response times."""
    return not KEY or (x_api_key is not None and hmac.compare_digest(x_api_key.strip().encode(), KEY.encode()))

def _auth(x_api_key: str | None):
    if not _key_ok(x_api_key):
        raise HTTPException(401, "bad api key")

def _unlink(p):
    try: Path(p).unlink(missing_ok=True)
    except OSError: pass

def _worker():
    while True:
        jid = q.get()
        with lock: j = jobs.get(jid)
        if not j or j["cancel"].is_set():
            if j:
                j["status"] = "cancelled"; _unlink(j["path"])   # cancelled while queued: its upload is never processed
            continue
        j["status"] = "running"
        def on_stage(s, p, j=j): j["stage"], j["progress"] = s, p
        try:
            r = pipeline.process(j["path"], j["targets"], on_stage, j["cancel"])
            j.update(status="done", language=r["language"], srt=r["srt"], cues=r["cues"], progress=1.0)
        except pipeline.Cancelled:
            j["status"] = "cancelled"
        except BaseException as e:
            # SystemExit or the like from a GPU/C library must fail this job, not end the one worker: every later job
            # would wait "queued" forever while health said ok (run 200)
            j.update(status="failed", error=f"{type(e).__name__}: {e}"); traceback.print_exc()
        finally:
            _unlink(j["path"])
WORKER = threading.Thread(target=_worker, daemon=True); WORKER.start()

def sweep_leftovers(folder: Path = WORK, older_than_s: float = 3600) -> int:
    """Uploads left by an engine that was stopped or crashed with jobs waiting: the job list lives in memory, so nothing
    else ever removes them, and each is a whole film's audio (run 64). Only files older than an hour, in case a second
    engine shares the folder."""
    n, cutoff = 0, time.time() - older_than_s
    for f in folder.glob("*"):
        try:
            if f.is_file() and len(f.stem) == 32 and all(c in "0123456789abcdef" for c in f.stem) and f.stat().st_mtime < cutoff:
                f.unlink(); n += 1
        except OSError:
            pass
    if n: print(f"asubz: removed {n} leftover upload(s) from {folder}")
    return n
sweep_leftovers()

def _prune():
    cutoff = time.time() - 24 * 3600
    for k in [k for k, v in jobs.items() if v["created"] < cutoff and v["status"] in ("done", "failed", "cancelled")]:
        jobs.pop(k, None)

@app.get("/v1/health")
def health(x_api_key: str | None = Header(None)):
    """Unauthenticated, so clients can tell "unreachable" from "wrong key": key_ok says whether their key would work.
    503 when the worker has stopped: jobs would only pile up, so clients wait as for an engine that is down."""
    if not WORKER.is_alive(): raise HTTPException(503, "the engine's worker has stopped; restart the engine")
    with lock: running = sum(1 for j in jobs.values() if j["status"] == "running")
    # features: "styles" = an English .srt may carry {\an8} and <i>…</i> lines, kept in the translations (run 175)
    return {"ok": True, "queued": q.qsize(), "running": running, "key_ok": _key_ok(x_api_key), "features": ["styles"]}

@app.post("/v1/jobs")
async def create(file: UploadFile = File(...), targets: str = Form("sv,es"), x_api_key: str | None = Header(None)):
    _auth(x_api_key)
    tg = tuple(t for t in (x.strip() for x in targets.split(",")) if t)
    if any(t not in VALID for t in tg): raise HTTPException(400, f"targets must be from {sorted(VALID)}")
    jid = uuid.uuid4().hex; dst = WORK / f"{jid}{_suffix(file.filename)}"
    await run_in_threadpool(_save_upload, file, dst)   # don't block the event loop while copying a large upload
    with lock:
        _prune()
        jobs[jid] = dict(id=jid, status="queued", stage="queued", progress=0.0, path=dst, targets=tg, created=time.time(),
                         cancel=threading.Event(), language=None, srt={}, cues={}, error=None)
        q.put(jid)
    return {"id": jid}

def _suffix(name: str | None) -> str:
    """The upload's extension (".srt" means only translate), letters and digits only: a name like "a.srt:x" made an NTFS
    alternate data stream on Windows, and its empty base file was left behind (run 320)."""
    s = Path(name or "a").suffix
    return s if re.fullmatch(r"\.[A-Za-z0-9]{1,7}", s) else ""

def _save_upload(file: UploadFile, dst: Path):
    try:
        with dst.open("wb") as f: shutil.copyfileobj(file.file, f)
    except BaseException:
        _unlink(dst)   # a dropped or cancelled upload must not leave a partial file in the work folder
        raise

def _job(jid):
    with lock: j = jobs.get(jid)
    if not j: raise HTTPException(404, "no such job")
    return j

@app.get("/v1/jobs/{jid}")
def status(jid: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid)
    with lock: return {k: j[k] for k in ("id", "status", "stage", "progress", "language", "cues", "error")}

@app.get("/v1/jobs/{jid}/srt/{lang}", response_class=PlainTextResponse)
def srt(jid: str, lang: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid)
    if j["status"] != "done": raise HTTPException(409, f"job is {j['status']}")
    if lang not in j["srt"]: raise HTTPException(404, "language not produced")
    return j["srt"][lang]

@app.delete("/v1/jobs/{jid}")
def delete(jid: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid); j["cancel"].set()   # a running job stops at its next check (per speech region)
    with lock:
        if j["status"] in ("done", "failed", "cancelled"): jobs.pop(jid, None)
    return {"ok": True}
