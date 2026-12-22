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

HOLE_MIN, HOLE_VAD = 0.8, 0.5

def _speech_probs(mix: np.ndarray) -> np.ndarray:
    from faster_whisper.vad import get_vad_model
    return np.asarray(get_vad_model()(np.pad(mix, (0, 512 - mix.shape[0] % 512)))).reshape(-1)

def fill_holes(words: list, mix: np.ndarray, probs: np.ndarray, a0: float, b0: float, pad: float, recognize) -> list:
    """Like LocalTranscriber.FillHoles: a hole of HOLE_MIN s or more in a chunk's words where the VAD is sure of speech
    (mean probability >= HOLE_VAD) is transcribed again on its own, between the words around it (run 52)."""
    if not words: return words
    win = 512 / 16000
    def vad(x, y):
        i, j = max(0, int(x / win)), min(len(probs), int(np.ceil(y / win)))
        return float(probs[i:j].mean()) if j > i else 0.0
    holes = [(a0 + pad, words[0][0], a0, words[0][1])]
    holes += [(words[i][1], words[i + 1][0], words[i][0], words[i + 1][1]) for i in range(len(words) - 1)]
    holes.append((words[-1][1], b0 - pad, words[-1][0], b0))
    out = list(words)
    for frm, to, wa, wb in holes:
        if to - frm < HOLE_MIN or vad(frm, to) < HOLE_VAD: continue
        s0, s1 = max(0, int(wa * 16000)), min(len(mix), int(wb * 16000))
        if s1 - s0 < 1600: continue
        res = recognize(mix[s0:s1])
        if junk_chunk(res.text): continue
        out += [w for w in _words(res, s0 / 16000) if frm + 0.05 < (w[0] + w[1]) / 2 < to - 0.05]
    return sorted(out, key=lambda w: w[0])

def transcribe_english(wav: Path, pad: float = 0.4) -> Result:
    m = _load()
    mix = _read_wav(wav)
    reg = _regions([mix])
    probs = _speech_probs(mix)
    rec = lambda x: m.recognize(x, sample_rate=16000)
    cuts = [(reg[i][1] + reg[i + 1][0]) / 2 for i in range(len(reg) - 1)]
    words = []
    for i, (a, b) in enumerate(reg):
        lo = -1.0 if i == 0 else cuts[i - 1]; hi = 1e9 if i == len(reg) - 1 else cuts[i]
        a0, b0 = max(0.0, a - pad), min(len(mix) / 16000, b + pad)
        chunk = mix[int(a0 * 16000):int(b0 * 16000)]
        if len(chunk) < 1600: continue
        res = m.recognize(chunk, sample_rate=16000)
        if junk_chunk(res.text): continue
        cw = fill_holes(_words(res, a0), mix, probs, a0, b0, pad, rec)
        words += [w for w in cw if lo <= (w[0] + w[1]) / 2 < hi]
    return Result("en", 1.0, build_cues(words))
