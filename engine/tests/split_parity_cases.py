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

GUARD_WORDS = ["Hmm.", "Mm-hmm.", "Uh-huh", "Ah!", "Ha ha", "♪", "♪ ♪", "-", "- Where?", "- Here.", "Mr.", "Dr.", "Smith",
               "St.", "Louis", "no", "no,", "no.", "No!", "go", "Go!", "I", "said", "it's", "fine.", "Okay?", "What?!", "etc.",
               "...", "…", "\"Run!\"", "Yes", "sir.", "U.S.", "3.5", "a.m.", "gonna", "be", "there", "Hey,", "you", "(laughs)",
               "[door", "slams]", "sí", "ja", "Él", "dijo:", "¿Qué?", "¡Vamos!", "la", "la", "la", "la"]

def guard_cases(seed: int = 283, n: int = 400):
    r = random.Random(seed)
    def text(lo, hi): return " ".join(r.choice(GUARD_WORDS) for _ in range(r.randint(lo, hi)))
    return {"texts": [text(1, 12) for _ in range(n)],
            "pairs": [{"output": text(1, 30), "source": text(1, 10)} for _ in range(n)],
            "batches": [[text(1, 10) for _ in range(r.randint(1, 6))] for _ in range(n // 4)]}

def fake_translate(batch):
    """What both sides' guarded() get as the model: plain to write alike in C# (every word reversed in order)."""
    return [" ".join(reversed(t.split())) for t in batch]

def guard_answers(L, g):
    g["non_speech"] = [L.non_speech(t) for t in g["texts"]]
    g["turns"] = [L.turns(t) for t in g["texts"]]
    g["sentences"] = [L.sentences(t) for t in g["texts"]]
    g["clean"] = [L.clean(p["output"], p["source"]) for p in g["pairs"]]
    g["tame"] = [L.tame(p["output"], p["source"]) for p in g["pairs"]]
    g["guarded"] = [L.guarded(b, fake_translate) for b in g["batches"]]
    return g

def cue_fake(batch):
    """The model for whole translations: each text's words reversed, and every text of a word count divisible by three
    lengthened, so that long lines get split (simple to write alike in C#)."""
    out = []
    for t in batch:
        w = t.split()
        out.append(" ".join(reversed(w)) + (" y un poco más largo que antes" if len(w) % 3 == 0 else ""))
    return out

def cue_cases(seed: int = 284, n: int = 150):
    r = random.Random(seed)
    films = []
    for _ in range(n):
        t, cues = 0.0, []
        for _ in range(r.randint(1, 10)):
            text = " ".join(r.choice(WORDS + GUARD_WORDS) for _ in range(r.randint(1, 14)))
            kind = r.random()
            if kind < 0.1: text = "♪ " + text + " ♪"
            elif kind < 0.2: text = "<i>" + text + "</i>"
            elif kind < 0.27: text = "{\\an8}" + text
            elif kind < 0.37: text = "- " + text + "\n- " + r.choice(GUARD_WORDS)
            elif kind < 0.45: text = text.replace(" ", "\n", 1)
            start = round(t + r.choice([-0.5, 0.0, 0.1, 0.8, 1.5, 2.0]), 3)
            end = round(max(start + 0.05, start + r.uniform(0.2, 6.0)), 3)
            cues.append({"start": start, "end": end, "text": text}); t = max(t, end)
        films.append({"cues": cues})
    return films

def cue_answers(L, films):
    from asubz_engine.cues import Cue
    for f in films:
        f["out"] = [{"start": c.start, "end": c.end, "text": c.text}
                    for c in L.translate_cues([Cue(c["start"], c["end"], c["text"]) for c in f["cues"]], "en", "es", translate=cue_fake)]
    return films

def answers(L, units, splits):
    from asubz_engine.cues import Cue
    for u in units: u["units"] = L._units([Cue(c["start"], c["end"], c["text"]) for c in u["cues"]])
    for s in splits: s["parts"] = L._split(s["text"], s["weights"])
    return {"units": units, "splits": splits, "guards": guard_answers(L, guard_cases()), "films": cue_answers(L, cue_cases())}

FIXTURE = Path(__file__).resolve().parent / "fixtures" / "split_parity.json"

if __name__ == "__main__":
    import sys; sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
    import importlib, types
    for name in ("sentencepiece", "ctranslate2", "huggingface_hub"):
        try: importlib.import_module(name)
        except Exception:
            m = types.ModuleType(name); m.snapshot_download = None; sys.modules[name] = m
    L = importlib.import_module("asubz_engine.translate")
    FIXTURE.write_text(json.dumps(answers(L, *cases()), ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print("wrote", FIXTURE)
