"""English ensemble: per speech region, four candidates (Parakeet / Whisper large-v3, each on the raw mix and on the
Demucs dialogue stem). The candidate that agrees most with the others wins (small bonus for Parakeet on the raw mix,
which is the most accurate and least hallucination-prone single system in our benchmarks)."""
from __future__ import annotations
import re
from pathlib import Path
import jiwer
from . import transcribe as T, parakeet as P, separate
from .cues import build_cues

def _norm(t: str) -> str:
    # digits are kept: candidates that differ only in a number ("3 o'clock" / "4 o'clock") must not count as identical
    return re.sub(r"\s+", " ", re.sub(r"[^a-z0-9' ]", " ", t.lower().replace("-", " "))).strip()

def _sim(a: str, b: str) -> float:
    a, b = _norm(a), _norm(b)
    if not a and not b: return 1.0
    if not a or not b: return 0.0
    return max(0.0, 1 - jiwer.wer(a, b))

def transcribe_ensemble(wav: Path, separate_dialogue: bool = True, pad: float = 0.4, p_bonus: float = 0.15,
                        check=None) -> T.Result:
    """`check` is called between separation pieces and speech regions; it raises to cancel the job."""
    check = check or (lambda: None)
    mix = T._read_wav(wav)
    voc = None
    if separate_dialogue:
        try: voc = separate.vocals(mix, check=check)
        finally: separate.unload()
    srcs = {"mix": mix, **({"voc": voc} if voc is not None else {})}
    reg = T._regions(list(srcs.values()))
    cuts = [(reg[i][1] + reg[i + 1][0]) / 2 for i in range(len(reg) - 1)]
    pk = P._load(); wh = T.load(T.MODELS["default"])
    chosen = []
    for i, (a, b) in enumerate(reg):
        check()
        lo = -1.0 if i == 0 else cuts[i - 1]; hi = 1e9 if i == len(reg) - 1 else cuts[i]
        a0, b0 = max(0.0, a - pad), min(len(mix) / 16000, b + pad)
        cands: dict[str, list] = {}
        for sn, arr in srcs.items():
            chunk = arr[int(a0 * 16000):int(b0 * 16000)]
            if len(chunk) >= 1600:
                res = pk.recognize(chunk, sample_rate=16000)
                cands[f"P_{sn}"] = [] if T.junk_chunk(res.text) else P._words(res, a0)
            ws, _ = T._chunk_words(wh, arr, a, b, "en", "transcribe", pad=pad)
            cands[f"W_{sn}"] = [(w[0], w[1], w[2].strip()) for w in ws]
        cands = {k: [w for w in v if lo <= (w[0] + w[1]) / 2 < hi] for k, v in cands.items()}
        txt = {k: " ".join(w[2] for w in v) for k, v in cands.items()}
        names = list(cands)
        score = {n: sum(_sim(txt[n], txt[o]) for o in names if o != n) + (p_bonus if n == "P_mix" else 0) for n in names}
        chosen += cands[max(names, key=score.get)]
    chosen.sort(key=lambda w: w[0])
    return T.Result("en", 1.0, build_cues(chosen), chosen)
