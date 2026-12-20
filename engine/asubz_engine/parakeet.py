"""English ASR with NVIDIA Parakeet-TDT 0.6B v2 (ONNX, onnx-asr): best accuracy/robustness/speed in our benchmarks.
Speech regions (Silero VAD, sensitive) are transcribed as isolated chunks; word timings come from token timestamps."""
from __future__ import annotations
from pathlib import Path
import numpy as np
import onnx_asr
from .cues import build_cues
from .transcribe import Result, _read_wav, _regions, junk_chunk

_model = None
def _load():
    global _model
    if _model is None:
        _model = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v2", quantization="int8").with_timestamps()
    return _model

def _words(res, offset: float):
    words, cur = [], None
    for tok, st, en in zip(res.tokens, res.timestamps, res.end_timestamps):
        if cur is None or tok.startswith(" "):
            if cur: words.append(tuple(cur))
            cur = [st + offset, en + offset, tok.strip()]
        else:
            cur[1] = en + offset; cur[2] += tok
    if cur: words.append(tuple(cur))
    return [w for w in words if w[2]]

def transcribe_english(wav: Path, pad: float = 0.4) -> Result:
    m = _load()
    mix = _read_wav(wav)
    reg = _regions([mix])
    cuts = [(reg[i][1] + reg[i + 1][0]) / 2 for i in range(len(reg) - 1)]
    words = []
    for i, (a, b) in enumerate(reg):
        lo = -1.0 if i == 0 else cuts[i - 1]; hi = 1e9 if i == len(reg) - 1 else cuts[i]
        a0, b0 = max(0.0, a - pad), min(len(mix) / 16000, b + pad)
        chunk = mix[int(a0 * 16000):int(b0 * 16000)]
        if len(chunk) < 1600: continue
        res = m.recognize(chunk, sample_rate=16000)
        if junk_chunk(res.text): continue
        words += [w for w in _words(res, a0) if lo <= (w[0] + w[1]) / 2 < hi]
    return Result("en", 1.0, build_cues(words))
