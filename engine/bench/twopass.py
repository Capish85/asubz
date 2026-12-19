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
VAD1 = dict(threshold=0.4, min_silence_duration_ms=500, speech_pad_ms=400)
def tr(x, vad=None, **kw):
    segs, _ = model.transcribe(x, language="en", vad_filter=vad is not None, vad_parameters=vad, condition_on_previous_text=False,
                               beam_size=5, word_timestamps=True, **kw)
    return [(w.start, w.end, w.word) for s in segs for w in (s.words or [])]
def score(words):
    o = jiwer.process_words(ref_text, norm(" ".join(w[2] for w in words)))
    return dict(wer=round(o.wer * 100, 1), recall=round(o.hits / N * 100, 1), dels=o.deletions, ins=o.insertions)
for prefix in sys.argv[1:]:
    for snr in (10, 3, -3):
        w = T._read_wav(Path(f"bench/noisy/{prefix}_snr{snr}.wav"))
        p1 = tr(w, VAD1)
        sp = get_speech_timestamps(w, VadOptions(threshold=0.25, min_silence_duration_ms=300, speech_pad_ms=200, min_speech_duration_ms=400))
        added = []
        for s in sp:
            a, b = s["start"] / 16000, s["end"] / 16000
            cov = sum(max(0, min(b, x[1]) - max(a, x[0])) for x in p1) / max(b - a, 1e-6)
            if cov < 0.3:
                a0, b0 = max(0, a - 0.5), min(len(w) / 16000, b + 0.5)
                for x in tr(w[int(a0 * 16000):int(b0 * 16000)], None, no_speech_threshold=None, log_prob_threshold=None, compression_ratio_threshold=None):
                    added.append((x[0] + a0, x[1] + a0, x[2]))
        allw = sorted(p1 + added)
        print(prefix, f"snr{snr}", "pass1", score(p1), "| +pass2", score(allw), f"(re-ran {sum(1 for _ in added)} words)", flush=True)
