"""English-pivot pipeline: audio -> English cues -> Swedish / Spanish cues."""
from __future__ import annotations
import subprocess, tempfile, threading
from pathlib import Path
from typing import Callable
from .audio import probe_audio, pick_stream, extract_wav
from . import transcribe as T
from .translate import translate_cues, unload
from .cues import to_srt, from_srt

class Cancelled(Exception):
    pass

def to_wav16k(src: Path, dst: Path, ffmpeg: str = "ffmpeg") -> Path:
    """Any audio (or video) file -> 16 kHz mono PCM, from the best dialogue stream (not ffmpeg's own pick, which is
    the stream with the most channels, possibly a dub or commentary). Multichannel: dialogue-weighted down-mix."""
    try:
        streams = probe_audio(src)
    except Exception:
        streams = []
    if streams:
        return extract_wav(src, pick_stream(streams), dst, ffmpeg)
    subprocess.run([ffmpeg, "-v", "error", "-y", "-i", str(src), "-vn", "-sn", "-af", "aresample=16000:async=1:first_pts=0",
                    "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", str(dst)], check=True)
    return dst

def process(audio: Path, targets=("sv", "es"), on_stage: Callable[[str, float], None] | None = None,
            cancel: threading.Event | None = None) -> dict:
    """Returns {'language': detected, 'srt': {'en': text, 'sv': text, ...}, 'cues': {lang: count}}. An .srt upload is a
    video's own English subtitles: only translated (written by people, a better source than a transcript)."""
    stage = on_stage or (lambda s, p: None)
    def check():
        if cancel is not None and cancel.is_set(): raise Cancelled()
    if Path(audio).suffix.lower() == ".srt":
        cues = from_srt(Path(audio).read_text(encoding="utf-8-sig", errors="replace"))
        if not cues: raise ValueError("the uploaded subtitles have no lines")
        srt, counts = {}, {}
        try:
            for i, t in enumerate(targets):
                stage(f"translate:{t}", 0.05 + 0.9 * i / max(1, len(targets)))
                tc = translate_cues(cues, "en", t); srt[t] = to_srt(tc); counts[t] = sum(1 for c in tc if c.text.strip()); check()
        finally:
            unload()
        stage("done", 1.0)
        return dict(language="en", srt=srt, cues=counts)
    with tempfile.TemporaryDirectory() as d:
        stage("prepare", 0.02); wav = to_wav16k(audio, Path(d) / "a.wav"); check()
        stage("language", 0.05); lang, _ = T.detect_language(wav); check()
        stage("transcribe", 0.10)
        try:
            if lang == "en":
                from .ensemble import transcribe_ensemble
                en = transcribe_ensemble(wav, check=check)
            else:
                stems = {}
                en = T.transcribe_robust(wav, lang, task="translate", check=check, stems=stems)
            check()
            # audio in one of the target languages (Swedish films): its subtitle is transcribed in that language, not
            # translated to English and back, which loses meaning both ways (run 71); MODELS gives Swedish KBLab
            native = None
            if lang != "en" and lang in targets:
                stage(f"transcribe:{lang}", 0.55)
                native = T.transcribe_robust(wav, lang, task="transcribe", check=check, stems=stems); check()
        finally:
            T._cache.clear()   # free GPU memory also when the job fails or is cancelled
    srt = {"en": to_srt(en.cues)}; counts = {"en": len(en.cues)}
    try:
        for i, t in enumerate(targets):
            if native is not None and t == lang:
                srt[t] = to_srt(native.cues); counts[t] = sum(1 for c in native.cues if c.text.strip()); continue
            stage(f"translate:{t}", 0.7 + 0.28 * i / max(1, len(targets)))
            tc = translate_cues(en.cues, "en", t); srt[t] = to_srt(tc); counts[t] = sum(1 for c in tc if c.text.strip()); check()
    finally:
        unload()
    stage("done", 1.0)
    return dict(language=lang, srt=srt, cues=counts)

def run(media: Path, out_dir: Path | None = None, targets=("sv", "es")) -> dict[str, Path]:
    """CLI helper: pick the best audio stream of a media file and write <name>.<lang>.srt next to it."""
    out_dir = out_dir or media.parent
    res = process(media, targets)
    outs = {}
    for lang, text in res["srt"].items():
        outs[lang] = out_dir / f"{media.stem}.{lang}.srt"; outs[lang].write_text(text, encoding="utf-8")
    return outs
