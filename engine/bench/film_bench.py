"""Film benchmark on Tears of Steel (CC-BY, Blender): WER + timing vs official en subs, hallucination test on the
music/FX-only stem, 5.1 down-mix test, and en->es translation vs official es subs."""
import sys, re, json, tempfile, time, unicodedata, statistics as st
sys.path.insert(0, ".")
import jiwer, sacrebleu
from pathlib import Path
from asubz_engine.audio import probe_audio, pick_stream, extract_wav
from asubz_engine import transcribe as T
from asubz_engine.translate import translate_cues
from asubz_engine.cues import Cue

D = Path("bench/tos")
def norm(s):
    s = unicodedata.normalize("NFKC", s.lower()); s = re.sub(r"[^\w\s']", " ", s); return re.sub(r"\s+", " ", s).strip()
def ts(x):
    h, m, r = x.split(":"); s, ms = r.split(","); return int(h) * 3600 + int(m) * 60 + int(s) + int(ms) / 1000
def read_srt(p):
    cues = []
    for blk in re.split(r"\n\s*\n", Path(p).read_text(encoding="utf-8-sig").strip()):
        l = blk.strip().splitlines()
        if len(l) >= 3 and "-->" in l[1]:
            a, b = l[1].split("-->"); cues.append(Cue(ts(a.strip()), ts(b.strip()), " ".join(l[2:])))
    return cues
def run(name, path, model, lang="en"):
    with tempfile.TemporaryDirectory() as d:
        s = pick_stream(probe_audio(path), lang); wav = extract_wav(path, s, Path(d) / "a.wav")
        t = time.time(); from asubz_engine.ensemble import transcribe_ensemble; r = transcribe_ensemble(wav); return r, time.time() - t, s

ref = read_srt(D / "TOS-en.srt"); ref_es = read_srt(D / "TOS-es.srt")
out = {}
for model in ("large-v3",):
    for src in ("tears_of_steel_720p.mov", "surround.ac3"):
        r, secs, s = run(src, D / src, model)
        hyp_text = norm(" ".join(c.text for c in r.cues)); ref_text = norm(" ".join(c.text for c in ref))
        wer = jiwer.wer(ref_text, hyp_text) * 100
        offs = []
        for rc in ref:
            rw = set(norm(rc.text).split())
            best = max((c for c in r.cues if abs(c.start - rc.start) < 6),
                       key=lambda c: len(rw & set(norm(c.text).split())) / (len(rw) or 1), default=None)
            if best and len(rw & set(norm(best.text).split())) / (len(rw) or 1) >= 0.5: offs.append(abs(best.start - rc.start))
        key = f"{model}|{src}"
        out[key] = dict(wer=round(wer, 1), ref_cues=len(ref), hyp_cues=len(r.cues), matched=len(offs),
                        med_offset_s=round(st.median(offs), 2) if offs else None,
                        p95_offset_s=round(sorted(offs)[int(len(offs) * .95) - 1], 2) if len(offs) > 2 else None,
                        channels=s.channels, secs=round(secs, 1), max_cue_s=round(max(c.end - c.start for c in r.cues), 1))
        print(key, out[key], flush=True)
        if model == "large-v3" and src == "tears_of_steel_720p.mov":
            Path("bench/tos_hyp_en.srt").write_text(__import__("asubz_engine.cues", fromlist=["x"]).to_srt(r.cues), encoding="utf-8")
            en_cues = r.cues
    r, secs, s = run("music", D / "music_fx_only.aif", model)
    out[f"{model}|music_fx_only"] = dict(cues=len(r.cues), text=" / ".join(c.text for c in r.cues)[:300])
    print(model, "music_fx_only", out[f"{model}|music_fx_only"], flush=True)
T._cache.clear()
es = translate_cues(en_cues, "en", "es")
hyp = norm(" ".join(c.text.replace("\n", " ") for c in es)); rf = norm(" ".join(c.text for c in ref_es))
out["en->es vs official es subs (from our own ASR)"] = dict(chrf2=round(sacrebleu.corpus_chrf([hyp], [[rf]], word_order=2).score, 1))
print(out["en->es vs official es subs (from our own ASR)"])
Path("bench/film_results.json").write_text(json.dumps(out, indent=1, ensure_ascii=False))
