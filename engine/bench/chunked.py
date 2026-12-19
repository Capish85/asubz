import sys, json, re, time
sys.path.insert(0, ".")
import numpy as np, jiwer
from pathlib import Path
from faster_whisper.vad import get_speech_timestamps, VadOptions
from asubz_engine import transcribe as T

ref = json.load(open("bench/noisy/ref.json"))
def norm(t): return re.sub(r"\s+", " ", re.sub(r"[^a-z' ]", " ", t.lower().replace("-", " "))).strip()
ref_text = norm(" ".join(r["text"] for r in ref)); N = len(ref_text.split())
model = T.load("large-v3")

def chunks(w, thr, gap_merge, maxlen=20.0):
    sp = get_speech_timestamps(w, VadOptions(threshold=thr, min_silence_duration_ms=250, speech_pad_ms=150, min_speech_duration_ms=250))
    segs = [[s["start"] / 16000, s["end"] / 16000] for s in sp]
    out = []
    for a, b in segs:
        if out and a - out[-1][1] < gap_merge and b - out[-1][0] <= maxlen: out[-1][1] = b
        else: out.append([a, b])
    return out

def run(w, thr=0.3, gap=1.0, pad=0.4):
    words = []
    for a, b in chunks(w, thr, gap):
        a0, b0 = max(0, a - pad), min(len(w) / 16000, b + pad)
        segs, _ = model.transcribe(w[int(a0 * 16000):int(b0 * 16000)], language="en", vad_filter=False, condition_on_previous_text=False,
                                   beam_size=5, word_timestamps=True, no_speech_threshold=0.8, compression_ratio_threshold=2.4, log_prob_threshold=-1.5)
        for s in segs:
            if s.no_speech_prob > 0.9: continue
            words += [(x.start + a0, x.end + a0, x.word) for x in (s.words or [])]
    return words
def score(words):
    o = jiwer.process_words(ref_text, norm(" ".join(w[2] for w in words)))
    return dict(wer=round(o.wer * 100, 1), recall=round(o.hits / N * 100, 1), dels=o.deletions, subs=o.substitutions, ins=o.insertions)
for prefix in sys.argv[1:]:
    for snr in (10, 3, -3):
        w = T._read_wav(Path(f"bench/noisy/{prefix}_snr{snr}.wav"))
        t = time.time(); r = run(w); print(prefix, f"snr{snr}", score(r), f"{time.time()-t:.0f}s", flush=True)
