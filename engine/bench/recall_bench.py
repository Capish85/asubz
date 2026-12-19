import sys, json, re, time
sys.path.insert(0, ".")
import jiwer
from pathlib import Path
from asubz_engine import transcribe as T

ref = json.load(open("bench/noisy/ref.json"))
def norm(t): return re.sub(r"\s+", " ", re.sub(r"[^a-z' ]", " ", t.lower().replace("-", " "))).strip()
ref_text = norm(" ".join(r["text"] for r in ref))
model = T.load(sys.argv[1] if len(sys.argv) > 1 else "large-v3")

def derepeat(words, maxrep=2):
    """drop loops: the same 1-4 word phrase repeated more than maxrep times in a row"""
    out = list(words)
    for n in (1, 2, 3, 4):
        i = 0; res = []
        while i < len(out):
            res.append(out[i]); i += 1
            k = len(res)
            if k >= n * (maxrep + 1) and all(res[-n:] == res[-n * (j + 1):len(res) - n * j] for j in range(1, maxrep + 1)):
                del res[-n:]
        out = res
    return out

PREFIX = sys.argv[2] if len(sys.argv) > 2 else "mix"
CFGS = {
 "A_vad0.4_current": dict(vad=dict(threshold=0.4, min_silence_duration_ms=500, speech_pad_ms=400)),
 "B_vad0.2_long": dict(vad=dict(threshold=0.2, min_silence_duration_ms=2000, speech_pad_ms=600)),
 "C_novad": dict(vad=None),
}
res = {}
for snr in (10, 3, -3):
    w = T._read_wav(Path(f"bench/noisy/{PREFIX}_snr{snr}.wav"))
    for name, c in CFGS.items():
        t = time.time()
        def tr(x):
            segs, _ = model.transcribe(x, language="en", task="transcribe", vad_filter=c["vad"] is not None,
                vad_parameters=c["vad"], condition_on_previous_text=False, beam_size=5, no_speech_threshold=c.get("nst", 0.6),
                compression_ratio_threshold=c.get("cr", 2.2), log_prob_threshold=c.get("lpt", -1.0), temperature=c.get("temp", [0.0, 0.2, 0.4]))
            return [s for s in segs if s.avg_logprob > c.get("keep", -1.5)]
        if c.get("chunk"):
            L = c["chunk"] * 16000; segs = []
            for i in range(0, len(w), L): segs += tr(w[i:i + L])
        else:
            segs = tr(w)
        hyp = derepeat(norm(" ".join(s.text for s in segs)).split())
        o = jiwer.process_words(ref_text, " ".join(hyp))
        n = len(ref_text.split())
        res[f"{PREFIX}|snr{snr}|{name}"] = dict(wer=round(o.wer * 100, 1), recall=round(o.hits / n * 100, 1), dels=o.deletions, subs=o.substitutions, ins=o.insertions, secs=round(time.time() - t))
        print(f"snr{snr}", name, res[f"{PREFIX}|snr{snr}|{name}"], flush=True)
Path(f"bench/recall_{PREFIX}.json").write_text(json.dumps(res, indent=1))
