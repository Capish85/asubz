"""Timing accuracy: true speech onset/offset per LibriSpeech utterance (Silero VAD on the clean flac) vs our output."""
import sys, json, glob, statistics as st
sys.path.insert(0, ".")
import soundfile as sf
from pathlib import Path
from faster_whisper.vad import get_speech_timestamps, VadOptions
from asubz_engine import parakeet as P, transcribe as T
from asubz_engine.cues import build_cues
ref = json.load(open("bench/noisy/ref.json"))
paths = {Path(p).stem: p for p in glob.glob("bench/libri/x/LibriSpeech/test-clean/*/*/*.flac")}
truth = []
for r in ref:
    a, _ = sf.read(paths[r["id"]], dtype="float32")
    sp = get_speech_timestamps(a, VadOptions(threshold=0.5, min_silence_duration_ms=2000, speech_pad_ms=0))
    truth.append((r["start"] + sp[0]["start"] / 16000, r["start"] + sp[-1]["end"] / 16000))
def words_of(wav):
    mix = T._read_wav(wav); reg = T._regions([mix]); out = []
    cuts = [(reg[i][1] + reg[i + 1][0]) / 2 for i in range(len(reg) - 1)]
    m = P._load()
    for i, (a, b) in enumerate(reg):
        lo = -1.0 if i == 0 else cuts[i - 1]; hi = 1e9 if i == len(reg) - 1 else cuts[i]
        a0, b0 = max(0, a - .4), min(len(mix) / 16000, b + .4)
        res = m.recognize(mix[int(a0 * 16000):int(b0 * 16000)], sample_rate=16000)
        out += [w for w in P._words(res, a0) if lo <= (w[0] + w[1]) / 2 < hi]
    return out
def stats(v):
    return f"median {st.median(v):+.2f}s, p90 |err| {sorted(abs(x) for x in v)[int(len(v)*.9)-1]:.2f}s"
def evaluate(words, label, shift=0.0):
    words = [(w[0] + shift, w[1] + shift, w[2]) for w in words]
    cues = build_cues(words)
    fs, le, cs, ce = [], [], [], []
    for (ts, te) in truth:
        w = [x for x in words if ts - 0.4 <= x[0] and x[1] <= te + 0.4]
        if not w: continue
        fs.append(w[0][0] - ts); le.append(w[-1][1] - te)
        c1 = next((c for c in cues if c.start - 0.1 <= w[0][0] <= c.end), None); c2 = next((c for c in cues if c.start <= w[-1][0] <= c.end + 0.1), None)
        if c1: cs.append(c1.start - ts)
        if c2: ce.append(c2.end - te)
    print(f"{label} shift={shift:+.2f}\n  first word start vs true onset : {stats(fs)}\n  last word end vs true offset   : {stats(le)}\n  cue start vs true onset        : {stats(cs)}\n  cue end vs true offset         : {stats(ce)}")
if __name__ == "__main__":
    from asubz_engine.ensemble import transcribe_ensemble
    for snr in (99, 3):
        r = transcribe_ensemble(Path(f"bench/noisy/mix_snr{snr}.wav"))
        evaluate([w[:3] for w in r.words], f"ensemble snr{snr}")
