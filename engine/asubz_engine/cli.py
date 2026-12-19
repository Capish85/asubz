import argparse, tempfile, time
from pathlib import Path
from .audio import probe_audio, pick_stream, extract_wav
from .transcribe import transcribe
from .cues import to_srt

def main():
    ap = argparse.ArgumentParser(prog="asubz")
    ap.add_argument("media"); ap.add_argument("-l", "--lang", help="spoken language (en/sv/es); auto if omitted")
    ap.add_argument("-o", "--out"); ap.add_argument("--model")
    a = ap.parse_args()
    media = Path(a.media)
    streams = probe_audio(media); st = pick_stream(streams, a.lang)
    print(f"audio stream #{st.index} {st.codec} {st.channels}ch lang={st.language}")
    with tempfile.TemporaryDirectory() as d:
        t = time.time(); wav = extract_wav(media, st, Path(d) / "a.wav"); print(f"extract {time.time()-t:.1f}s")
        t = time.time(); r = transcribe(wav, a.lang, a.model)
        print(f"asr {time.time()-t:.1f}s lang={r.language} p={r.language_prob:.2f} cues={len(r.cues)}")
    out = Path(a.out) if a.out else media.with_suffix(f".{r.language}.srt")
    out.write_text(to_srt(r.cues), encoding="utf-8"); print("wrote", out)

if __name__ == "__main__":
    main()
