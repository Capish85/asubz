"""Exact-reference noisy test: LibriSpeech utterances placed in a 'film' timeline over the Tears of Steel
music+FX stem (no dialogue) at several SNRs."""
import sys, json, random, glob, subprocess, tempfile
sys.path.insert(0, ".")
import numpy as np, soundfile as sf
from pathlib import Path

rnd = random.Random(7)
SR = 16000
utts = []
for tf in glob.glob("bench/libri/x/LibriSpeech/test-clean/*/*/*.trans.txt"):
    for line in open(tf, encoding="utf-8"):
        uid, text = line.strip().split(" ", 1); utts.append((uid, text.lower(), str(Path(tf).parent / f"{uid}.flac")))
rnd.shuffle(utts)
chosen, total = [], 0
for u in utts:
    a, sr = sf.read(u[2], dtype="float32")
    d = len(a) / sr
    if d > 12: continue
    chosen.append((u, a)); total += d
    if total > 420: break          # ~7 min of speech

tl, ref, t = [], [], 0.0
tl.append(np.zeros(int(2 * SR), np.float32)); t += 2
for (uid, text, _), a in chosen:
    ref.append(dict(id=uid, text=text, start=round(t, 2), end=round(t + len(a) / SR, 2)))
    tl.append(a); t += len(a) / SR
    gap = rnd.choice([0.3, 0.6, 1.0, 2.0, 4.0, 8.0]); tl.append(np.zeros(int(gap * SR), np.float32)); t += gap
speech = np.concatenate(tl); n = len(speech)
active = np.abs(speech) > 0.01
with tempfile.TemporaryDirectory() as d:
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", "bench/tos/music_fx_only.aif", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", f"{d}/m.wav"], check=True)
    m, _ = sf.read(f"{d}/m.wav", dtype="float32")
reps = int(np.ceil(n / len(m))); noise = np.tile(m, reps)[:n]
rms = lambda x: float(np.sqrt(np.mean(x ** 2)) + 1e-9)
s_rms = rms(speech[active])
for snr in (10, 3, -3, 99):
    g = 0.0 if snr == 99 else s_rms / rms(noise) / (10 ** (snr / 20))
    mix = speech + noise * g
    mix /= max(1.0, np.abs(mix).max() / 0.95)
    sf.write(f"bench/noisy/mix_snr{snr}.wav", mix, SR, subtype="PCM_16")
json.dump(ref, open("bench/noisy/ref.json", "w"), indent=1)
print(len(ref), "utterances,", round(n / SR / 60, 1), "min,", sum(len(r["text"].split()) for r in ref), "words")
