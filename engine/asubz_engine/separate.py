"""Dialogue isolation with Demucs (htdemucs): returns the 'vocals' stem (speech) as 16 kHz mono."""
from __future__ import annotations
import numpy as np, torch, torchaudio
from demucs.pretrained import get_model
from demucs.apply import apply_model

_model = None
def _load(name="htdemucs"):
    global _model
    if _model is None:
        _model = get_model(name).cuda().eval()
    return _model

def unload():
    global _model
    _model = None
    torch.cuda.empty_cache()

SEGMENT_S = 600.0   # separated in pieces so GPU memory stays flat for any film length (2 h whole needs > 12 GB)
CONTEXT_S = 5.0     # extra audio on each side of a piece, discarded afterwards, so piece edges sound like the rest

def vocals(wav16k: np.ndarray, name="htdemucs", segment_s: float = SEGMENT_S, check=None) -> np.ndarray:
    """Dialogue stem, same length as the input. `check` is called between pieces (raises to cancel)."""
    m = _load(name)
    n = len(wav16k); out = np.zeros(n, np.float32)
    seg, ctx = int(segment_s * 16000), int(CONTEXT_S * 16000)
    for s0 in range(0, n, seg):
        if check: check()
        a, b = max(0, s0 - ctx), min(n, s0 + seg + ctx)
        v = _vocals_piece(m, wav16k[a:b])
        if len(v) < b - a: v = np.pad(v, (0, b - a - len(v)))   # resampling can lose a sample at the end
        k = min(seg, n - s0)
        out[s0:s0 + k] = v[s0 - a:s0 - a + k]
    return out

@torch.inference_mode()
def _vocals_piece(m, wav16k: np.ndarray) -> np.ndarray:
    x = torch.from_numpy(np.ascontiguousarray(wav16k)).float()[None]   # (1, n)
    x = torchaudio.functional.resample(x, 16000, m.samplerate).repeat(2, 1)[None].cuda()   # (1, 2, n) stereo
    ref = x.mean(0)
    x = (x - ref.mean()) / (ref.std() + 1e-8)
    out = apply_model(m, x, split=True, overlap=0.25, device="cuda", progress=False)[0]
    v = out[m.sources.index("vocals")] * (ref.std() + 1e-8) + ref.mean()
    v = torchaudio.functional.resample(v.mean(0, keepdim=True), m.samplerate, 16000)[0]
    return v.clamp(-1, 1).cpu().numpy().astype(np.float32)
