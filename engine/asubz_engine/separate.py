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

@torch.inference_mode()
def vocals(wav16k: np.ndarray, name="htdemucs") -> np.ndarray:
    m = _load(name)
    x = torch.from_numpy(wav16k).float()[None]                       # (1, n)
    x = torchaudio.functional.resample(x, 16000, m.samplerate).repeat(2, 1)[None].cuda()   # (1, 2, n) stereo
    ref = x.mean(0)
    x = (x - ref.mean()) / (ref.std() + 1e-8)
    out = apply_model(m, x, split=True, overlap=0.25, device="cuda", progress=False)[0]
    v = out[m.sources.index("vocals")] * (ref.std() + 1e-8) + ref.mean()
    v = torchaudio.functional.resample(v.mean(0, keepdim=True), m.samplerate, 16000)[0]
    return v.clamp(-1, 1).cpu().numpy().astype(np.float32)
