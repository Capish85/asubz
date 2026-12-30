"""Deep-dive run 12: Whisper loop removal and translation guards (no models: heavy imports are stubbed)."""
from __future__ import annotations
import importlib, random, sys, types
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


def test_runaway_translations_are_tamed_like_the_plugin(engine):
    _, L = engine
    cases = [   # same cases as RunawayTranslationTests in the plugin
        ("Werner Spitz.", "Werner Spitz. Jag är här för att träffa dig.", "Werner Spitz."),
        ("Donald!", "Donald, jag är här.", "Donald!"),
        ("Nanti Shibarunda Todono Ropio, Mundayaru",
         "I enlighet med artikel 2 i förordning (EU) nr 1307/2013 ska kommissionen i enlighet med artikel 3 i förordning (EU) nr 1307/2013 anta",
         "Nanti Shibarunda Todono Ropio, Mundayaru"),
        ("Oh go no kane.", "Nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej,", "Nej, nej, nej"),
        ("Ore no saiko no kokukyo aji wagai.", "No sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé", "No sé, no sé, no sé"),
        ("Go, go, go, you got it, yeah.", "Kör, kör, kör, kör, kör, ja.", "Kör, kör, kör, kör, ja."),
    ]
    for en, out, want in cases:
        assert L.tame(out, en) == want, en
    for en, out in [("Miss it, Tiaru.", "No, no, no."), ("Anyway,", "De todos modos,"), ("Where is the car?", "Var är bilen?"),
                    ("OK.", "OK, då."), ("I'm going home now, I think.", "Jag tror att jag går hem nu.")]:
        assert L.tame(out, en) == out, en
    assert L.guarded(["Donald!"], lambda t: ["Donald, jag är här." for _ in t]) == ["Donald!"]


def test_translate_cues_uses_the_guards(engine):
    _, L = engine
    from asubz_engine.cues import Cue
    cues = [Cue(1, 2, "Hmm."), Cue(3, 5, "We should go.")]
    res = L.translate_cues(cues, "en", "es", translate=lambda t: ["Deberíamos irnos." for _ in t])
    assert [c.text for c in res] == ["Hmm.", "Deberíamos irnos."]


def test_wrong_wav_format_is_a_clear_error_even_under_O(engine, tmp_path):
    import wave
    T, _ = engine
    p = tmp_path / "stereo.wav"
    with wave.open(str(p), "wb") as w:
        w.setnchannels(2); w.setsampwidth(2); w.setframerate(44100); w.writeframes(b"\0" * 400)
    with pytest.raises(ValueError, match="44100 Hz, 2 ch"):
        T._read_wav(p)


def test_ensemble_compares_numbers(engine, monkeypatch):
    for name in ("onnx_asr", "jiwer"):
        try: importlib.import_module(name)
        except Exception: pytest.skip(f"{name} not installed")
    sys.modules.pop("asubz_engine.ensemble", None)
    E = importlib.import_module("asubz_engine.ensemble")
    assert E._sim("It's 3 o'clock.", "It's 4 o'clock.") < 1.0
    assert E._sim("It's 3 o'clock.", "it's 3 o'clock") == 1.0


def test_sentences_match_the_plugin_and_are_translated_one_by_one(engine):
    _, L = engine
    assert L.sentences("Where are you going? I'm going to Karma.") == ["Where are you going?", "I'm going to Karma."]
    assert L.sentences("Which would allow Dr. Grant to proceed.") == ["Which would allow Dr. Grant to proceed."]
    assert L.sentences("C.A.R.L. said hi to the U.S. Army.") == ["C.A.R.L. said hi to the U.S. Army."]
    assert L.sentences("It costs 3.5 million. Wow.") == ["It costs 3.5 million.", "Wow."]
    assert L.sentences('He said "Go." Then he left.') == ['He said "Go."', "Then he left."]
    assert L.sentences("so I said no. and he left") == ["so I said no. and he left"]
    m = {"Where are you going?": "Vart ska du?", "I'm going to Karma.": "Jag ska till Karma.", "Here.": "Här."}
    sent = []
    def fake(t): sent.extend(t); return [m[x] for x in t]
    assert L.guarded(["Where are you going? I'm going to Karma.", "- Where are you going? - Here."], fake) == \
        ["Vart ska du? Jag ska till Karma.", "- Vart ska du? - Här."]
    assert len(sent) == 4
    assert L.guarded(["Hmm. Go home."], lambda t: ["Gå hem." for _ in t]) == ["Hmm. Gå hem."]


def test_a_dropped_clause_is_translated_again_clause_by_clause(engine):
    guarded = engine[1].guarded
    model = {
        "We ain't got no more bourbon though, I can tell you that.": "Vi har inte mer bourbon.",
        "We ain't got no more bourbon though": "Vi har dock ingen mer bourbon",
        "I can tell you that.": "Det kan jag säga dig.",
        "Okay, see you tomorrow at the office then.": "Okej, vi ses i morgon på kontoret då.",
    }
    calls = []
    def tr(segs):
        calls.append(list(segs)); return [model.get(s, "?") for s in segs]
    res = guarded(["We ain't got no more bourbon though, I can tell you that.", "Okay, see you tomorrow at the office then."], tr)
    assert res == ["Vi har dock ingen mer bourbon, det kan jag säga dig.", "Okej, vi ses i morgon på kontoret då."]
    assert len(calls) == 2


def test_a_hole_where_the_vad_hears_speech_is_transcribed_again(engine, monkeypatch):
    import numpy as np, types, importlib
    monkeypatch.setitem(sys.modules, "onnx_asr", types.ModuleType("onnx_asr"))
    sys.modules.pop("asubz_engine.parakeet", None)
    P = importlib.import_module("asubz_engine.parakeet")
    R = types.SimpleNamespace
    mix = np.zeros(16000 * 6, dtype=np.float32)
    probs = np.zeros(len(mix) // 512 + 1); probs[int(2.0 / 0.032):int(3.6 / 0.032)] = 0.9   # speech 2.0-3.6 s
    words = [(0.5, 1.0, "they"), (1.0, 1.4, "are"), (4.0, 4.5, "disrupting")]
    calls = []
    def rec(x):
        calls.append(len(x) / 16000)   # window from "are" to "disrupting": 1.0-4.5 s
        return R(text="are how best disrupting", tokens=[" are", " how", " best", " disrupting"],
                 timestamps=[0.0, 1.2, 1.8, 3.0], end_timestamps=[0.4, 1.6, 2.2, 3.5])
    out = P.fill_holes(words, mix, probs, 0.0, 6.0, 0.4, rec)
    assert [w[2] for w in out] == ["they", "are", "how", "best", "disrupting"]
    assert calls == [3.5]
    assert P.fill_holes(words, mix, np.zeros_like(probs), 0.0, 6.0, 0.4, rec) == words   # no speech: no second pass


def test_two_speakers_get_a_line_each():
    from asubz_engine.cues import _wrap
    assert _wrap("- Vaknar bara när deras... - Deras vampyrkollegor väcker dem.") == "- Vaknar bara när deras...\n- Deras vampyrkollegor väcker dem."
    assert _wrap("- Var? - Här.") == "- Var?\n- Här."


def test_swedish_audio_gets_its_swedish_subtitle_transcribed_not_translated_back(engine, monkeypatch, tmp_path):
    """Run 71: Swedish speech went to English (Whisper translate) and back to Swedish (Opus-MT)."""
    T, L = engine
    import importlib, sys
    sys.modules.pop("asubz_engine.pipeline", None)
    P = importlib.import_module("asubz_engine.pipeline")
    from asubz_engine.cues import Cue
    calls = []
    class R:
        def __init__(self, text): self.cues = [Cue(0.0, 1.0, text)]
    monkeypatch.setattr(P, "to_wav16k", lambda a, d: d)
    monkeypatch.setattr(P.T, "detect_language", lambda w: ("sv", 0.99))
    def robust(w, lang, task="transcribe", check=None, stems=None):
        calls.append((lang, task, id(stems))); return R("Hej då" if task == "transcribe" else "Goodbye")
    monkeypatch.setattr(P.T, "transcribe_robust", robust)
    monkeypatch.setattr(P, "translate_cues", lambda cues, src, t: [Cue(c.start, c.end, f"{t}:{c.text}") for c in cues])
    monkeypatch.setattr(P, "unload", lambda: None)
    r = P.process(tmp_path / "a.flac", ("sv", "es"))
    assert [c[:2] for c in calls] == [("sv", "translate"), ("sv", "transcribe")]
    assert calls[0][2] == calls[1][2]   # one dialogue separation shared by both passes (run 72)
    assert "Hej då" in r["srt"]["sv"] and "es:Goodbye" in r["srt"]["es"] and "Goodbye" in r["srt"]["en"]


def test_a_per_language_model_that_cannot_load_falls_back_to_large_v3(engine, monkeypatch):
    T, _ = engine
    loaded = []
    class WM:
        def __init__(self, name, **kw):
            if name.startswith("KBLab"): raise RuntimeError("not a CTranslate2 model")
            loaded.append(name)
    monkeypatch.setattr(T, "WhisperModel", WM); T._cache.clear()
    m = T.load("KBLab/kb-whisper-large")
    assert isinstance(m, WM) and loaded == ["large-v3"]


def test_the_dialogue_stem_is_computed_once_for_two_passes(engine, monkeypatch, tmp_path):
    T, _ = engine
    import numpy as np, sys, types, wave
    wav = tmp_path / "a.wav"
    with wave.open(str(wav), "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(16000); w.writeframes(np.zeros(16000, np.int16).tobytes())
    runs = []
    sep = types.ModuleType("asubz_engine.separate")
    sep.vocals = lambda mix, check=None: runs.append(1) or mix
    sep.unload = lambda: None
    monkeypatch.setitem(sys.modules, "asubz_engine.separate", sep)
    import asubz_engine; monkeypatch.setattr(asubz_engine, "separate", sep, raising=False)
    class Stop(Exception): pass
    monkeypatch.setattr(T, "load", lambda name: (_ for _ in ()).throw(Stop()))   # stop right after the stem
    stems = {}
    for task in ("translate", "transcribe"):
        try: T.transcribe_robust(wav, "sv", task=task, stems=stems)
        except Stop: pass
    assert len(runs) == 1 and "vocals" in stems


def test_clause_retry_keeps_a_thousands_comma(engine):
    _, L = engine
    sent: list[str] = []
    out = ["Jag."]
    L.retry_dropped(["I owe him 10,000 dollars, and he wants all of it back tonight."], out,
                    lambda t: (sent.extend(t), list(t))[1])
    assert sent == ["I owe him 10,000 dollars", "and he wants all of it back tonight."]   # run 75: "10" | "000 dollars"


def test_a_fast_translation_stays_up_into_the_pause(engine):
    _, L = engine
    C = L.Cue
    out = L._reading_time([C(10.0, 11.0, "Vi måste hitta henne innan solen går ner."), C(20.0, 21.0, "Det här tar längre tid än vi trodde."), C(21.5, 24.0, "Ja.")])
    assert abs(out[0].end - (10.0 + 41 / 17.0)) < 1e-6 and abs(out[1].end - 21.46) < 1e-6 and out[2].end == 24.0   # run 77


def test_a_fast_translation_starts_a_little_earlier(engine):
    _, L = engine
    C = L.Cue
    out = L._reading_time([C(5.0, 9.9, "Ja, ja."), C(10.0, 11.0, "Vi måste hitta henne innan solen går ner."), C(11.04, 13.0, "Nu.")])
    assert abs(out[1].start - 9.94) < 1e-6 and out[1].end == 11.0   # run 78: not into the previous cue


def test_a_translation_too_long_for_two_lines_becomes_two_cues(engine):
    _, L = engine
    text = "Det är ett engångserbjudande med 10 sekunders utgångsdatum, så det är bäst att du kommer till det."
    out = L._split_long([L.Cue(10.0, 14.4, text)])
    assert len(out) == 2 and out[0].text.replace("\n", " ").endswith(",")   # run 80
    assert all(len(l) <= 42 for c in out for l in c.text.split("\n"))
    assert out[0].start == 10.0 and out[1].end == 14.4 and out[1].start > out[0].end


def test_srt_upload_is_only_translated(engine, monkeypatch, tmp_path):
    """Run 116: the plugin sends a video's own English subtitles instead of its audio; the engine only translates."""
    T, L = engine
    sys.modules.pop("asubz_engine.pipeline", None)
    for name in ("asubz_engine.audio", "asubz_engine.ensemble"):
        try: importlib.import_module(name)
        except Exception: monkeypatch.setitem(sys.modules, name, types.ModuleType(name))
    a = sys.modules["asubz_engine.audio"]
    for f in ("probe_audio", "pick_stream", "extract_wav"):
        if not hasattr(a, f): setattr(a, f, None)
    P = importlib.import_module("asubz_engine.pipeline")
    from asubz_engine.cues import Cue, from_srt
    monkeypatch.setattr(P, "translate_cues", lambda cs, s, t: [Cue(c.start, c.end, t + ":" + c.text) for c in cs])
    monkeypatch.setattr(P, "unload", lambda: None)
    monkeypatch.setattr(P.T, "detect_language", lambda *a: (_ for _ in ()).throw(AssertionError("no speech step")))
    f = tmp_path / "x.srt"
    f.write_text("﻿1\r\n00:00:01,000 --> 00:00:02,500\r\nHello there.\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nTwo\r\nlines\r\n", encoding="utf-8")
    r = P.process(f, ("sv", "es"))
    assert r["language"] == "en" and "en" not in r["srt"]
    assert "sv:Hello there." in r["srt"]["sv"] and r["cues"] == {"sv": 2, "es": 2}
    assert [c.text for c in from_srt(r["srt"]["es"])] == ["es:Hello there.", "es:Two\nlines"]


def test_two_speakers_keep_their_own_lines_a_little_over_the_limit():
    from asubz_engine.cues import _wrap
    assert _wrap("- Är skyddsanordningen fortfarande aktuell? - Runt klockan.") == "- Är skyddsanordningen fortfarande aktuell?\n- Runt klockan."


def test_lyrics_marked_with_eighth_notes_or_hashes_count_as_sung():
    from asubz_engine.translate import _is_marked
    assert _is_marked("♫ Happy birthday ♫") and _is_marked("# Happy birthday #") and _is_marked("♪ La la ♪")
    assert not _is_marked("#1 fan") and not _is_marked("Hello")


def test_small_overlaps_are_trimmed_and_a_sign_during_dialogue_is_kept():
    from asubz_engine.translate import _trim_overlaps
    from asubz_engine.cues import Cue
    out = _trim_overlaps([Cue(1, 4, "We go."), Cue(2, 3.5, "DANGER"), Cue(5, 7, "Where?"), Cue(6.9, 9, "Out.")])
    assert out[0].end == 4 and abs(out[2].end - 6.9) < 1e-9 and out[3].end == 9


def test_top_and_italic_lines_are_translated_without_tags_and_tagged_again():
    from asubz_engine.translate import translate_cues
    from asubz_engine.cues import Cue
    seen = []
    def up(texts):
        seen.extend(texts); return [t.upper() for t in texts]
    out = translate_cues([Cue(1, 3, "Where are you going?"), Cue(3.2, 6, "{\\an8}<i>I knew he was lying.</i>"),
                          Cue(6.2, 8, "<i>Long ago.</i>"), Cue(8.2, 10, "Home.")], "en", "sv", translate=up)
    assert not any("<" in t or "{" in t for t in seen)
    assert [c.text.replace("\n", " ") for c in out] == ["WHERE ARE YOU GOING?", "{\\an8}<i>I KNEW HE WAS LYING.</i>", "<i>LONG AGO.</i>", "HOME."]


def test_health_lists_the_styles_feature():
    import inspect
    from asubz_engine import server
    assert '"features": ["styles"]' in inspect.getsource(server.health)


def test_a_sentence_carried_over_after_dots_is_one_unit():
    from asubz_engine.translate import _units
    from asubz_engine.cues import Cue
    assert _units([Cue(1, 2, "I was going to..."), Cue(2.1, 3, "...the store."), Cue(3.1, 4, "Wait..."), Cue(4.1, 5, "What?")]) == [[0, 1], [2], [3]]


def test_a_long_line_split_beside_an_overlapping_one_stays_in_start_order():
    from asubz_engine.translate import translate_cues
    from asubz_engine.cues import Cue
    out = translate_cues([Cue(12.8, 15.8, "A very long sentence that goes on and on well past the limit of a line, and then some more words."),
                          Cue(12.8, 12.9, "Sign.")], "en", "sv", translate=lambda ts: list(ts))
    assert len(out) > 2 and [c.start for c in out] == sorted(c.start for c in out)


# run 247: translate_cues on random subtitles, with translators that answer shorter, longer or with nothing
RANDOM_WORDS = "where are you going tonight I don't know the station is closed".split()
RANDOM_ENGINES = [
    lambda t: list(t),
    lambda t: [x + " " + x for x in t],
    lambda t: [x.split(" ")[0] for x in t],
    lambda t: ["" for _ in t],
    lambda t: [" ".join(["långtordigt"] * 30) for _ in t],
]


def test_translations_are_always_valid_subtitles(engine):
    _, L = engine
    rnd = random.Random(247)
    for run in range(1500):
        t, cues = 0.0, []
        for _ in range(rnd.randint(1, 30)):
            t += rnd.random() * 3
            text = " ".join(rnd.choice(RANDOM_WORDS) for _ in range(rnd.randint(1, 11))) + rnd.choice(["", ".", "?"])
            text = rnd.choice(["<i>" + text + "</i>", "{\\an8}" + text, "- " + text + " - Yes.", "♪ " + text + " ♪"] + [text] * 8)
            length = 0.3 + rnd.random() * 6
            cues.append(L.Cue(round(t, 3), round(t + length, 3), text))
            t += length * rnd.random()
        out = L.translate_cues(cues, "en", "sv", translate=RANDOM_ENGINES[run % len(RANDOM_ENGINES)])
        for c in out:
            assert c.end > c.start, (c.start, c.end, c.text)
            assert "<i>" not in c.text or c.text.index("<i>") < c.text.find("</i>"), c.text
            assert "{\\an8}" not in c.text or c.text.startswith("{\\an8}"), c.text
        assert all(a.start <= b.start + 1e-9 for a, b in zip(out, out[1:])), "out of order"


def test_split_parity_fixture_matches_the_engine(engine):
    """Run 282: the plugin's SplitParityTests checks its CueTranslator against this file, so a change to either side's
    grouping or splitting without the other fails one of the two. Rewrite it with `python tests/split_parity_cases.py`."""
    import json
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import split_parity_cases as P
    _, L = engine
    want = json.loads(P.FIXTURE.read_text(encoding="utf-8"))
    assert P.answers(L, *P.cases()) == want
