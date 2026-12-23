"""ASR with faster-whisper: VAD-gated, word timestamps, hallucination filtering."""
from __future__ import annotations
import os, sys, re
import wave
import numpy as np
from pathlib import Path
from dataclasses import dataclass


from faster_whisper import WhisperModel
from .cues import Cue, build_cues

# Per-language model choice; benchmark and adjust (see DESIGN.md). Swedish gets the KBLab fine-tune.
MODELS = {
    "default": "large-v3",
    "sv": "KBLab/kb-whisper-large",
}

@dataclass
class Result:
    language: str
    language_prob: float
    cues: list[Cue]
    words: list = None   # (start, end, text) of the chosen words, for diagnostics

_cache: dict[str, WhisperModel] = {}
def load(name: str, device="cuda", compute="float16") -> WhisperModel:
    if name not in _cache:
        _cache.clear()  # one model at a time on a 12 GB card
        try:
            _cache[name] = WhisperModel(name, device=device, compute_type=compute)
        except Exception as e:
            # a per-language model (KBLab for Swedish) that can't be fetched or isn't in CTranslate2 form must not fail
            # the job: large-v3 transcribes that language too, only a little less well (run 71)
            if name == MODELS["default"]: raise
            print(f"asubz: model {name} unavailable ({type(e).__name__}: {e}); using {MODELS['default']}")
            return load(MODELS["default"], device, compute)
    return _cache[name]

_JUNK = re.compile(r"(?i)(thanks for watching|subtitles by|amara\.org|undertexter|subtítulos (por|realizados))")

def junk_chunk(text: str) -> bool:
    """A long chunk is a credit-line hallucination only when the junk phrase is (nearly) all it says
    (keep in step with LocalTranscriber.IsJunkChunk in the plugin)."""
    if not _JUNK.search(text): return False
    return sum(1 for w in _JUNK.sub(" ", text).split() if any(c.isalnum() for c in w)) < 4

def _read_wav(p: Path) -> np.ndarray:
    with wave.open(str(p), "rb") as w:
        if (w.getframerate(), w.getnchannels(), w.getsampwidth()) != (16000, 1, 2):   # not assert: -O drops those
            raise ValueError(f"{p.name}: expected 16 kHz mono 16-bit WAV, got {w.getframerate()} Hz, "
                             f"{w.getnchannels()} ch, {8 * w.getsampwidth()}-bit")
        return np.frombuffer(w.readframes(w.getnframes()), np.int16).astype(np.float32) / 32768.0

def transcribe(wav: Path, language: str | None = None, model_name: str | None = None, task: str = "transcribe") -> Result:
    """task='translate' makes Whisper output English directly (needs large-v3, not turbo)."""
    name = model_name or MODELS.get(language or "", MODELS["default"])
    if task == "translate" and not model_name:
        name = MODELS["default"]
    model = load(name)
    segs, info = model.transcribe(
        _read_wav(wav), language=language, task=task, word_timestamps=True, vad_filter=True,
        vad_parameters=dict(threshold=0.4, min_silence_duration_ms=500, speech_pad_ms=400),
        condition_on_previous_text=False,        # stops repetition loops cascading
        no_speech_threshold=0.6, compression_ratio_threshold=2.2, log_prob_threshold=-1.0,
        temperature=[0.0, 0.2, 0.4], beam_size=5)
    words = []
    for s in segs:
        if _JUNK.search(s.text) or s.no_speech_prob > 0.8:
            continue
        ws = [[w.start, w.end, w.word] for w in (s.words or [])]
        # Whisper sometimes pins a segment's first word(s) to the previous speech chunk; pull it next to its neighbour
        for i in range(len(ws) - 2, -1, -1):
            if ws[i + 1][0] - ws[i][1] > 2.0:
                dur = min(ws[i][1] - ws[i][0], 0.4)
                ws[i][1] = ws[i + 1][0] - 0.02; ws[i][0] = ws[i][1] - dur
        words.extend(tuple(w) for w in ws)
    return Result(info.language, info.language_probability, build_cues(words))


# ---------------------------------------------------------------------------------------------------------
# Robust path: raw mix + separated dialogue, best transcript chosen per speech region.
# ---------------------------------------------------------------------------------------------------------
from faster_whisper.vad import get_speech_timestamps, VadOptions

_VAD_MAIN = dict(threshold=0.4, min_silence_duration_ms=500, speech_pad_ms=400)

def _words(model: WhisperModel, arr: np.ndarray, language: str | None, task: str):
    segs, info = model.transcribe(
        arr, language=language, task=task, word_timestamps=True, vad_filter=True, vad_parameters=_VAD_MAIN,
        condition_on_previous_text=False, no_speech_threshold=0.6, compression_ratio_threshold=2.2,
        log_prob_threshold=-1.0, temperature=[0.0, 0.2, 0.4], beam_size=5)
    out = []
    for s in segs:
        if _JUNK.search(s.text) or s.no_speech_prob > 0.8:
            continue
        ws = [[w.start, w.end, w.word, w.probability] for w in (s.words or [])]
        for i in range(len(ws) - 2, -1, -1):          # first word pinned to earlier speech -> pull next to neighbour
            if ws[i + 1][0] - ws[i][1] > 2.0:
                dur = min(ws[i][1] - ws[i][0], 0.4)
                ws[i][1] = ws[i + 1][0] - 0.02; ws[i][0] = ws[i][1] - dur
        out.extend(tuple(w) for w in ws)
    return out, info

def _regions(arrs: list[np.ndarray], gap: float = 1.0, maxlen: float = 25.0):
    spans = []
    for a in arrs:
        spans += [(s["start"] / 16000, s["end"] / 16000) for s in get_speech_timestamps(
            # 0.15 like the plugin's TranscribeOptions (run 33: shouted lines over action and quiet asides were missed at 0.3)
            a, VadOptions(threshold=0.15, min_silence_duration_ms=250, speech_pad_ms=150, min_speech_duration_ms=250))]
    spans.sort()
    out: list[list[float]] = []
    for a, b in spans:
        if out and a - out[-1][1] < gap and b - out[-1][0] <= maxlen:
            out[-1][1] = max(out[-1][1], b)
        else:
            out.append([a, b])
    return out

def _derepeat(ws, maxrep: int = 4):
    """Drop whisper loops: the same 1-4 word phrase repeated more than maxrep times in a row. Real speech repeats too
    ("Go! Go! Go!", "No, no, no, no"), Whisper's loops run on for many more, so up to 4 repeats are kept (was 2,
    which cut the third "Go!")."""
    out = list(ws)
    for n in (1, 2, 3, 4):
        res = []
        for w in out:
            res.append(w)
            k = len(res)
            if k >= n * (maxrep + 1):
                toks = [x[2].strip().lower() for x in res]
                if all(toks[-n:] == toks[-n * (j + 1):k - n * j] for j in range(1, maxrep + 1)):
                    del res[-n:]
        out = res
    return out

def _chunk_words(model, arr, a, b, language, task, pad=0.4):
    a0, b0 = max(0.0, a - pad), min(len(arr) / 16000, b + pad)
    segs, info = model.transcribe(
        arr[int(a0 * 16000):int(b0 * 16000)], language=language, task=task, word_timestamps=True, vad_filter=False,
        condition_on_previous_text=False, no_speech_threshold=0.8, compression_ratio_threshold=2.4,
        log_prob_threshold=-1.5, temperature=[0.0, 0.2, 0.4], beam_size=5)
    ws = []
    for s in segs:
        if _JUNK.search(s.text) or s.no_speech_prob > 0.9:
            continue
        ws += [(w.start + a0, w.end + a0, w.word, w.probability) for w in (s.words or [])]
    return _derepeat(ws), info

def transcribe_robust(wav: Path, language: str | None = None, task: str = "transcribe",
                      model_name: str | None = None, separate_dialogue: bool = True, check=None, stems: dict | None = None) -> Result:
    """Per speech region, transcribe the raw mix and (optionally) the Demucs dialogue stem as isolated chunks and
    keep the more confident transcript. Isolated chunks avoid Whisper's long-form skipping on noisy audio."""
    from . import separate
    check = check or (lambda: None)
    mix = _read_wav(wav)
    name = model_name or MODELS.get(language or "", MODELS["default"])
    if task == "translate" and not model_name:
        name = MODELS["default"]
    voc = None
    if separate_dialogue:
        # stems: shared by two passes over the same audio (a Swedish film: to English, then in Swedish), so Demucs
        # runs once (run 72)
        if stems is not None and "vocals" in stems: voc = stems["vocals"]
        else:
            try: voc = separate.vocals(mix, check=check)
            finally: separate.unload()
            if stems is not None: stems["vocals"] = voc
    model = load(name)
    lang = language
    if lang is None:
        lang = model.transcribe(mix[:16000 * 60], language=None, vad_filter=True)[1].language
    srcs = [mix] + ([voc] if voc is not None else [])
    chosen, prob = [], 0.0
    reg = _regions(srcs)
    cuts = [(reg[i][1] + reg[i + 1][0]) / 2 for i in range(len(reg) - 1)]
    for i, (a, b) in enumerate(reg):
        check()
        lo = -1.0 if i == 0 else cuts[i - 1]; hi = 1e9 if i == len(reg) - 1 else cuts[i]
        best, best_score = [], -1.0
        for arr in srcs:
            ws, info = _chunk_words(model, arr, a, b, lang, task)
            ws = [w for w in ws if lo <= (w[0] + w[1]) / 2 < hi]     # padding must not duplicate neighbours' words
            sc = sum(w[3] for w in ws)
            if sc > best_score:
                best, best_score = ws, sc
        chosen += best
    chosen.sort(key=lambda w: w[0])
    return Result(lang, 1.0, build_cues([w[:3] for w in chosen]))


def decide_language(samples: list[tuple[str, float, float]], min_speech: float = 5.0) -> tuple[str, float]:
    """samples: (language, probability, seconds of speech) per 30 s sample. English is the pivot and the default:
    only samples with real speech vote, and another language wins only with a majority of those samples, twice
    English's score and decent confidence, so a song or one foreign scene can't send an English film down the
    translate path."""
    votes: dict[str, float] = {}; count: dict[str, int] = {}
    for lang, prob, speech in samples:
        if speech < min_speech: continue
        votes[lang] = votes.get(lang, 0.0) + prob; count[lang] = count.get(lang, 0) + 1
    if not votes: return "en", 0.0
    top = max(votes, key=votes.get); voted = sum(count.values())
    en = (votes.get("en", 0.0), count.get("en", 0))
    if top != "en" and count[top] >= 2 and count[top] * 2 > voted and votes[top] >= 2 * en[0] \
            and votes[top] / count[top] >= 0.6:
        return top, votes[top] / count[top]
    return "en", en[0] / max(1, en[1])

def detect_language(wav: Path, model_name: str | None = None) -> tuple[str, float]:
    """Five 30 s samples spread across the file (the opening is often music or silence), see decide_language."""
    arr = _read_wav(wav); n = len(arr); model = load(model_name or MODELS["default"])
    samples = []
    for frac in (0.1, 0.3, 0.5, 0.7, 0.9):
        a = int(n * frac); x = arr[a:a + 16000 * 30]
        if len(x) < 16000 * 5: continue
        _, info = model.transcribe(x, language=None, vad_filter=True, vad_parameters=_VAD_MAIN, beam_size=1)
        samples.append((info.language, info.language_probability, getattr(info, "duration_after_vad", len(x) / 16000)))
    return decide_language(samples)
