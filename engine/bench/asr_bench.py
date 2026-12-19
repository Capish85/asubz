"""ASR benchmark on FLEURS test: WER per language/model through the real Asubz transcribe() path."""
import sys, io, json, re, time, tempfile, unicodedata
sys.path.insert(0, ".")
import pandas as pd, soundfile as sf, numpy as np, jiwer
from pathlib import Path
from asubz_engine import transcribe as T

N = int(sys.argv[1]) if len(sys.argv) > 1 else 40
LANGS = {"en": "en_us", "sv": "sv_se", "es": "es_419"}
RUNS = [("en", "large-v3"), ("en", "large-v3-turbo"), ("es", "large-v3"), ("es", "large-v3-turbo"),
        ("sv", "large-v3"), ("sv", "large-v3-turbo"), ("sv", "KBLab/kb-whisper-large")]

def norm(s):
    s = unicodedata.normalize("NFKC", s.lower())
    s = re.sub(r"[^\w\s]", " ", s)
    return re.sub(r"\s+", " ", s).strip()

out = {}
for lang, model in RUNS:
    df = pd.read_csv(f"bench/fleurs/data/{LANGS[lang]}/test.tsv", sep="	", header=None, quoting=3,
                     names=["id", "file", "raw", "transcription", "chars", "n", "gender"])
    df = df.sample(min(N, len(df)), random_state=1)
    refs, hyps, secs, dur = [], [], 0.0, 0.0
    with tempfile.TemporaryDirectory() as d:
        for i, row in enumerate(df.itertuples()):
            a, sr = sf.read(f"bench/fleurs/x_{LANGS[lang]}/test/{row.file}", dtype="int16")
            assert sr == 16000, sr
            if a.ndim > 1: a = a[:, 0]
            wav = Path(d) / f"{i}.wav"; sf.write(wav, a, 16000, subtype="PCM_16")
            dur += len(a) / 16000
            t = time.time()
            r = T.transcribe(wav, language=lang, model_name=model)
            secs += time.time() - t
            hyps.append(norm(" ".join(c.text.replace("\n", " ") for c in r.cues)))
            refs.append(norm(row.transcription))
    wer = jiwer.wer(refs, hyps); cer = jiwer.cer(refs, hyps)
    empty = sum(1 for h in hyps if not h)
    out[f"{lang}/{model}"] = dict(wer=round(wer * 100, 2), cer=round(cer * 100, 2), empty=empty, n=len(df),
                                  audio_s=round(dur), proc_s=round(secs), rtf=round(secs / dur, 3))
    print(lang, model, out[f"{lang}/{model}"], flush=True)
    Path("bench/asr_results.json").write_text(json.dumps(out, indent=1))
