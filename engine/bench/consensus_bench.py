import sys, json, re, time, itertools
sys.path.insert(0, ".")
import numpy as np, jiwer, onnx_asr
from pathlib import Path
from asubz_engine import transcribe as T
ref = json.load(open("bench/noisy/ref.json"))
def norm(t): return re.sub(r"\s+", " ", re.sub(r"[^a-z' ]", " ", t.lower().replace("-", " "))).strip()
rt = norm(" ".join(r["text"] for r in ref)); N = len(rt.split())
pk = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v2", quantization="int8")
wh = T.load("large-v3")
def score(txt):
    o = jiwer.process_words(rt, norm(txt))
    return dict(wer=round(o.wer * 100, 1), recall=round(o.hits / N * 100, 1), dels=o.deletions, subs=o.substitutions, ins=o.insertions)
def sim(a, b):
    a, b = norm(a), norm(b)
    if not a and not b: return 1.0
    if not a or not b: return 0.0
    return max(0.0, 1 - jiwer.wer(a, b))
res = {}
for snr in (99, 10, 3, -3):
    mix = T._read_wav(Path(f"bench/noisy/mix_snr{snr}.wav"))
    voc = T._read_wav(Path(f"bench/noisy/voc_snr{snr}.wav")) if snr != 99 else None
    srcs = [mix] + ([voc] if voc is not None else [])
    reg = T._regions(srcs)
    sel = {"P_mix": [], "consensus": [], "consensus_pref_P": []}
    for a, b in reg:
        cands = {}
        a0, b0 = max(0, a - .4), min(len(mix) / 16000, b + .4)
        for nm, arr in (("mix", mix), ("voc", voc)):
            if arr is None: continue
            cands["P_" + nm] = pk.recognize(arr[int(a0 * 16000):int(b0 * 16000)], sample_rate=16000)
            ws, _ = T._chunk_words(wh, arr, a, b, "en", "transcribe")
            cands["W_" + nm] = " ".join(w[2] for w in ws)
        names = list(cands)
        sc = {n: sum(sim(cands[n], cands[o]) for o in names if o != n) for n in names}
        best = max(names, key=lambda n: sc[n])
        bestP = max(names, key=lambda n: sc[n] + (0.15 if n == "P_mix" else 0))
        sel["P_mix"].append(cands["P_mix"]); sel["consensus"].append(cands[best]); sel["consensus_pref_P"].append(cands[bestP])
    for k, v in sel.items():
        res[f"snr{snr}|{k}"] = score(" ".join(v)); print(f"snr{snr}", k, res[f"snr{snr}|{k}"], flush=True)
json.dump(res, open("bench/consensus.json", "w"), indent=1)
