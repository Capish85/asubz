import sys, json, re, time
sys.path.insert(0, ".")
import numpy as np, soundfile as sf
from pathlib import Path
from asubz_engine import separate
for snr in (10, 3, -3):
    w, _ = sf.read(f"bench/noisy/mix_snr{snr}.wav", dtype="float32")
    t = time.time(); v = separate.vocals(w); print(snr, "sep", round(time.time() - t, 1), "s", v.shape)
    sf.write(f"bench/noisy/voc_snr{snr}.wav", v, 16000, subtype="PCM_16")
