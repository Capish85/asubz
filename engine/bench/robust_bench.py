import sys, json, re, time
sys.path.insert(0, ".")
import jiwer
from pathlib import Path
from asubz_engine import transcribe as T
ref = json.load(open("bench/noisy/ref.json"))
def norm(t): return re.sub(r"\s+", " ", re.sub(r"[^a-z' ]", " ", t.lower().replace("-", " "))).strip()
rt = norm(" ".join(r["text"] for r in ref)); N = len(rt.split())
for snr in (99, 10, 3, -3):
    for sep in (True,):
        t = time.time(); r = T.transcribe_robust(Path(f"bench/noisy/mix_snr{snr}.wav"), "en", separate_dialogue=sep)
        o = jiwer.process_words(rt, norm(" ".join(c.text.replace("\n", " ") for c in r.cues)))
        print(f"snr{snr}", "robust" if sep else "raw   ", dict(wer=round(o.wer * 100, 1), recall=round(o.hits / N * 100, 1), dels=o.deletions, subs=o.substitutions, ins=o.insertions), f"{time.time()-t:.0f}s", flush=True)
