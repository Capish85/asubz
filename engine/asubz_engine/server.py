"""Asubz engine HTTP API. One GPU job at a time (queue). Run: uvicorn asubz_engine.server:app --host 0.0.0.0 --port 8765

POST   /v1/jobs            multipart: file=<audio>, targets=sv,es (optional)  -> {id}
GET    /v1/jobs/{id}       -> {status, stage, progress, language, cues, error}
GET    /v1/jobs/{id}/srt/{lang}   -> subtitle text (when status=done)
DELETE /v1/jobs/{id}       cancel/forget
GET    /v1/health
Optional auth: set ASUBZ_API_KEY and send header X-Api-Key.
"""
from __future__ import annotations
import os, queue, shutil, tempfile, threading, time, uuid, traceback
from pathlib import Path
from fastapi import FastAPI, File, Form, Header, HTTPException, UploadFile
from fastapi.responses import PlainTextResponse
from . import pipeline

app = FastAPI(title="Asubz engine")
WORK = Path(os.environ.get("ASUBZ_WORKDIR", tempfile.gettempdir())) / "asubz-jobs"; WORK.mkdir(parents=True, exist_ok=True)
KEY = os.environ.get("ASUBZ_API_KEY")
VALID = {"sv", "es"}
jobs: dict[str, dict] = {}
q: "queue.Queue[str]" = queue.Queue()
lock = threading.Lock()

def _auth(x_api_key: str | None):
    if KEY and x_api_key != KEY:
        raise HTTPException(401, "bad api key")

def _worker():
    while True:
        jid = q.get(); j = jobs.get(jid)
        if not j or j["cancel"].is_set():
            if j: j["status"] = "cancelled"
            continue
        j["status"] = "running"
        def on_stage(s, p, j=j): j["stage"], j["progress"] = s, p
        try:
            r = pipeline.process(j["path"], j["targets"], on_stage, j["cancel"])
            j.update(status="done", language=r["language"], srt=r["srt"], cues=r["cues"], progress=1.0)
        except pipeline.Cancelled:
            j["status"] = "cancelled"
        except Exception as e:
            j.update(status="failed", error=f"{type(e).__name__}: {e}"); traceback.print_exc()
        finally:
            try: Path(j["path"]).unlink(missing_ok=True)
            except OSError: pass
threading.Thread(target=_worker, daemon=True).start()

def _prune():
    cutoff = time.time() - 24 * 3600
    for k in [k for k, v in jobs.items() if v["created"] < cutoff and v["status"] in ("done", "failed", "cancelled")]:
        jobs.pop(k, None)

@app.get("/v1/health")
def health():
    return {"ok": True, "queued": q.qsize(), "running": sum(1 for j in jobs.values() if j["status"] == "running")}

@app.post("/v1/jobs")
async def create(file: UploadFile = File(...), targets: str = Form("sv,es"), x_api_key: str | None = Header(None)):
    _auth(x_api_key)
    tg = tuple(t for t in (x.strip() for x in targets.split(",")) if t)
    if any(t not in VALID for t in tg): raise HTTPException(400, f"targets must be from {sorted(VALID)}")
    jid = uuid.uuid4().hex; dst = WORK / f"{jid}{Path(file.filename or 'a').suffix[:8]}"
    with dst.open("wb") as f: shutil.copyfileobj(file.file, f)
    with lock:
        _prune()
        jobs[jid] = dict(id=jid, status="queued", stage="queued", progress=0.0, path=dst, targets=tg, created=time.time(),
                         cancel=threading.Event(), language=None, srt={}, cues={}, error=None)
        q.put(jid)
    return {"id": jid}

def _job(jid):
    j = jobs.get(jid)
    if not j: raise HTTPException(404, "no such job")
    return j

@app.get("/v1/jobs/{jid}")
def status(jid: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid)
    return {k: j[k] for k in ("id", "status", "stage", "progress", "language", "cues", "error")}

@app.get("/v1/jobs/{jid}/srt/{lang}", response_class=PlainTextResponse)
def srt(jid: str, lang: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid)
    if j["status"] != "done": raise HTTPException(409, f"job is {j['status']}")
    if lang not in j["srt"]: raise HTTPException(404, "language not produced")
    return j["srt"][lang]

@app.delete("/v1/jobs/{jid}")
def delete(jid: str, x_api_key: str | None = Header(None)):
    _auth(x_api_key); j = _job(jid); j["cancel"].set()
    if j["status"] in ("done", "failed", "cancelled"): jobs.pop(jid, None)
    return {"ok": True}
