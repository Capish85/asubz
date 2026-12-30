"""Random cases for the cue grouping and splitting that the plugin's CueTranslator and the engine's translate.py must
do alike (run 282). Run as a script to write tests/fixtures/split_parity.json from the engine's answers; the engine
test checks the file still matches the engine, and the plugin's SplitParityTests checks the plugin gives the same."""
from __future__ import annotations
import json, random
from pathlib import Path

WORDS = ["I", "you", "the", "store", "was", "going", "to", "no", "Where?", "here.", "really,", "okay!", "what", "Dean",
         "Sam", "we", "have", "a", "problem…", "monster", "hunting", "can't", "believe", "it", "-", "ja,", "ser", "så",
         "dónde", "está", "extraordinarily", "unbelievable.", "\"Run!\"", "”", "¿Qué?", "mm-hmm", "...the", "and..."]
ENDS = ["", ".", "?", "!", "…", "...", "\"", "”", ",", ""]

def cases(seed: int = 282, n_units: int = 300, n_splits: int = 300):
    r = random.Random(seed)
    units = []
    for _ in range(n_units):
        t, cues = 0.0, []
        for _ in range(r.randint(1, 9)):
            words = [r.choice(WORDS) for _ in range(r.randint(1, 8))]
            text = " ".join(words) + r.choice(ENDS)
            if r.random() < 0.2: text = "..." + text
            if r.random() < 0.2: text = text.replace(" ", "\n", 1)
            start = round(t + r.choice([0.0, 0.2, 0.8, 1.5, 1.6, 3.0]), 3)
            end = round(start + r.uniform(0.5, 4.0), 3)
            cues.append({"start": start, "end": end, "text": text}); t = end
        units.append({"cues": cues})
    splits = []
    for _ in range(n_splits):
        words = [r.choice(WORDS) for _ in range(r.randint(1, 90))]
        weights = [r.randint(1, 80) for _ in range(r.randint(1, 5))]
        splits.append({"text": " ".join(words), "weights": weights})
    return units, splits

def answers(L, units, splits):
    from asubz_engine.cues import Cue
    for u in units: u["units"] = L._units([Cue(c["start"], c["end"], c["text"]) for c in u["cues"]])
    for s in splits: s["parts"] = L._split(s["text"], s["weights"])
    return {"units": units, "splits": splits}

FIXTURE = Path(__file__).resolve().parent / "fixtures" / "split_parity.json"

if __name__ == "__main__":
    import sys; sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    import importlib, types
    for name in ("sentencepiece", "ctranslate2", "huggingface_hub"):
        try: importlib.import_module(name)
        except Exception:
            m = types.ModuleType(name); m.snapshot_download = None; sys.modules[name] = m
    L = importlib.import_module("asubz_engine.translate")
    FIXTURE.write_text(json.dumps(answers(L, *cases()), ensure_ascii=False, indent=0), encoding="utf-8")
    print("wrote", FIXTURE)
