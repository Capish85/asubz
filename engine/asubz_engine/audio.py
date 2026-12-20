"""Audio stream selection and extraction (any container/codec, via ffprobe/ffmpeg)."""
from __future__ import annotations
import json, subprocess
from dataclasses import dataclass
from pathlib import Path

@dataclass
class AudioStream:
    index: int          # absolute stream index
    codec: str
    channels: int
    language: str | None
    title: str
    default: bool
    commentary: bool
    duration: float | None

def probe_audio(path: Path, ffprobe: str = "ffprobe") -> list[AudioStream]:
    out = subprocess.run(
        [ffprobe, "-v", "error", "-select_streams", "a", "-show_streams", "-of", "json", str(path)],
        capture_output=True, text=True, check=True).stdout
    streams = []
    for s in json.loads(out).get("streams", []):
        tags = {k.lower(): v for k, v in (s.get("tags") or {}).items()}
        disp = s.get("disposition") or {}
        title = tags.get("title", "")
        low = title.lower()
        dur = s.get("duration") or tags.get("duration")
        try: dur = float(dur)
        except (TypeError, ValueError): dur = None
        streams.append(AudioStream(
            index=s["index"], codec=s.get("codec_name", "?"), channels=int(s.get("channels", 2)),
            language=tags.get("language"), title=title, default=bool(disp.get("default")),
            commentary=bool(disp.get("comment")) or any(w in low for w in ("commentary", "kommentar", "comentario", "descri", "visually impaired", "syntolk")),
            duration=dur))
    return streams

_ISO3 = {"eng": "en", "swe": "sv", "spa": "es", "ger": "de", "deu": "de", "fre": "fr", "fra": "fr", "ita": "it", "jpn": "ja",
         "kor": "ko", "chi": "zh", "zho": "zh", "rus": "ru", "por": "pt", "nld": "nl", "dut": "nl", "dan": "da", "nor": "no", "fin": "fi"}

def _lang(tag: str | None) -> str | None:
    """'eng', 'en-US', 'es-419' -> 'en', 'en', 'es' (the old tag[:2] made 'spa' -> 'sp' and 'swe' -> 'sw')."""
    if not tag: return None
    base = tag.strip().lower().replace("_", "-").split("-")[0]
    return _ISO3.get(base, base if len(base) == 2 else None)

def pick_stream(streams: list[AudioStream], prefer_lang: str | None = None) -> AudioStream:
    if not streams:
        raise RuntimeError("no audio streams in file")
    def score(s: AudioStream):
        return (not s.commentary, bool(prefer_lang and _lang(s.language) == _lang(prefer_lang)),
                s.default, s.channels, s.duration or 0)
    return max(streams, key=score)

def extract_wav(path: Path, stream: AudioStream, out: Path, ffmpeg: str = "ffmpeg") -> Path:
    """16 kHz mono PCM. Multichannel is down-mixed with the centre channel boosted (dialogue lives there)."""
    af = "aresample=16000:async=1:first_pts=0"
    if stream.channels > 2:
        af = "pan=mono|c0=1.0*FC+0.5*FL+0.5*FR,alimiter=limit=0.95:level=0,aresample=16000:async=1:first_pts=0"
    subprocess.run([ffmpeg, "-v", "error", "-y", "-i", str(path), "-map", f"0:{stream.index}",
                    "-vn", "-sn", "-af", af, "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", str(out)],
                   check=True)
    return out
