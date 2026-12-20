"""Deep-dive run 12: Whisper loop removal and translation guards (no models: heavy imports are stubbed)."""
from __future__ import annotations
import importlib, sys, types
from pathlib import Path
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


@pytest.fixture
def engine(monkeypatch):
    def stub(name, **attrs):
        m = types.ModuleType(name); m.__dict__.update(attrs); monkeypatch.setitem(sys.modules, name, m); return m
    try: import faster_whisper  # noqa: F401
    except Exception:
        stub("faster_whisper", WhisperModel=object)
        stub("faster_whisper.vad", get_speech_timestamps=None, VadOptions=None)
    for name in ("sentencepiece", "ctranslate2"):
        try: importlib.import_module(name)
        except Exception: stub(name)
    try: import huggingface_hub  # noqa: F401
    except Exception: stub("huggingface_hub", snapshot_download=None)
    for m in ("asubz_engine.transcribe", "asubz_engine.translate"): sys.modules.pop(m, None)
    T = importlib.import_module("asubz_engine.transcribe")
    L = importlib.import_module("asubz_engine.translate")
    return T, L


def _w(text: str):
    return [(i * 0.5, i * 0.5 + 0.4, " " + t, 0.9) for i, t in enumerate(text.split())]


def test_real_repetition_is_kept(engine):
    T, _ = engine
    for line in ("Go! Go! Go!", "No, no, no, no", "Ha ha ha ha"):
        assert [w[2].strip() for w in T._derepeat(_w(line))] == line.split()   # "Go! Go!" lost its third word before


def test_whisper_loops_are_still_cut(engine):
    T, _ = engine
    looped = T._derepeat(_w("I know " + "thank you " * 12))
    assert len(looped) <= 2 + 2 * 4
    assert [w[2].strip() for w in T._derepeat(_w("yes " * 30))] == ["yes"] * 4


def test_translation_guards_match_the_plugin(engine):
    _, L = engine
    sent = []
    def fake(texts):
        sent.extend(texts)
        table = {"Where?": "¿Dónde? - ¿Qué?", "Here.": "- Aquí.", "Jesus.": "- Jesús. - ¿Qué pasa?"}
        return [table[t] for t in texts]
    out = L.guarded(["Hmm.", "♪ ♪", "- Where? - Here.", "Jesus.", ""], fake)
    assert out == ["Hmm.", "♪ ♪", "- ¿Dónde? - Aquí.", "Jesús.", ""]
    assert sent == ["Where?", "Here.", "Jesus."]   # sounds never reach the model


def test_translate_cues_uses_the_guards(engine):
    _, L = engine
    from asubz_engine.cues import Cue
    cues = [Cue(1, 2, "Hmm."), Cue(3, 5, "We should go.")]
    res = L.translate_cues(cues, "en", "es", translate=lambda t: ["Deberíamos irnos." for _ in t])
    assert [c.text for c in res] == ["Hmm.", "Deberíamos irnos."]
