import sys, json, re, time
sys.path.insert(0, ".")
import numpy as np, soundfile as sf, jiwer, onnx_asr
from pathlib import Path
from asubz_engine import transcribe as T
ref = json.load(open("bench/noisy/ref.json"))
def norm(t): return re.sub(r"\s+", " ", re.sub(r"[^a-z' ]", " ", t.lower().replace("-", " "))).strip()
rt = norm(" ".join(r["text"] for r in ref)); N = len(rt.split())
m = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v2", quantization="int8")
def run(arrs_for_regions, arr, reg):
    out = []
    for a, b in reg:
        a0, b0 = max(0, a - 0.4), min(len(arr) / 16000, b + 0.4)
        out.append(m.recognize(arr[int(a0 * 16000):int(b0 * 16000)], sample_rate=16000))
    return " ".join(out)
def score(txt):
    o = jiwer.process_words(rt, norm(txt))
    return dict(wer=round(o.wer * 100, 1), recall=round(o.hits / N * 100, 1), dels=o.deletions, subs=o.substitutions, ins=o.insertions)
for snr in (99, 10, 3, -3):
    mix = T._read_wav(Path(f"bench/noisy/mix_snr{snr}.wav"))
    voc = T._read_wav(Path(f"bench/noisy/voc_snr{snr}.wav")) if snr != 99 else None
    srcs = [mix] + ([voc] if voc is not None else [])
    reg = T._regions(srcs)
    t = time.time(); print(f"snr{snr} parakeet mix-chunks", score(run(None, mix, reg)), f"{time.time()-t:.0f}s", flush=True)
    if voc is not None: print(f"snr{snr} parakeet voc-chunks", score(run(None, voc, reg)), flush=True)
