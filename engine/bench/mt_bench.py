"""Translation benchmark on FLORES-200 devtest (parallel en/sv/es): chrF++ and BLEU for all 6 directions.
Sentences are wrapped as single cues, the same path the plugin uses (cue in -> cue out)."""
import sys, json
sys.path.insert(0, ".")
import pandas as pd, sacrebleu
from pathlib import Path
from asubz_engine.cues import Cue
from asubz_engine.translate import translate_cues

N = int(sys.argv[1]) if len(sys.argv) > 1 else 200
code = {"en": "eng", "sv": "swe", "es": "spa"}
d = {k: open(f"bench/flores/x/flores101_dataset/devtest/{v}.devtest", encoding="utf-8").read().splitlines()[:N] for k, v in code.items()}
out = {}
for s in code:
    for t in code:
        if s == t: continue
        cues = [Cue(i * 10.0, i * 10.0 + 5, x) for i, x in enumerate(d[s])]
        hyp = [c.text.replace("\n", " ") for c in translate_cues(cues, s, t)]
        chrf = sacrebleu.corpus_chrf(hyp, [d[t]], word_order=2).score
        bleu = sacrebleu.corpus_bleu(hyp, [d[t]]).score
        out[f"{s}->{t}"] = dict(chrf2=round(chrf, 1), bleu=round(bleu, 1))
        print(s, t, out[f"{s}->{t}"], flush=True)
        Path("bench/mt_results.json").write_text(json.dumps(out, indent=1))
