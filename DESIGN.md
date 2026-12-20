# Asubz – design

Goal: a Jellyfin plugin that generates English, Swedish and Spanish subtitles from the **audio** of movies and
TV shows, whatever the container/codec (mkv, mp4, avi, ts, iso-extracted, DTS/TrueHD/AAC/...).

## Architecture

```
Jellyfin server
 └─ Asubz plugin (C#, net10.0, Jellyfin 12.x)
     ├─ Scheduled task + library-added hook  → finds items missing subtitles
     ├─ AudioExtractor (Jellyfin's ffmpeg)   → 16 kHz mono, dialogue-weighted down-mix, picks the right audio stream
     ├─ Built-in engine (default, CPU, ONNX Runtime)
     │    Silero VAD v6 → speech regions → Parakeet-TDT 0.6B v2 int8 per region (isolated chunks)
     │    → word timings → cue shaping (42 chars/line, 2 lines, 1–7 s, CPS 17)  — English
     │    → Opus-MT en→sv / en→es int8 per cue group (since v0.5)               — Swedish, Spanish
     ├─ EngineClient (optional)              → HTTP to the GPU engine below: non-English audio, full ensemble, NLLB
     └─ Config page                          → engine choice, CPU threads, languages, failures, engine check

Asubz GPU engine (optional, Python, FastAPI) – any machine with an NVIDIA GPU on the LAN
 ├─ English: Parakeet + Whisper large-v3, each on the raw mix and a Demucs dialogue stem, best per region
 ├─ Other spoken languages: Whisper large-v3 translate → English
 └─ English cues → Swedish / Spanish with NLLB-200 1.3B (cue-aware)
```

Why built in (v0.4): requiring a separate service defeated a one-click plugin install, and most Jellyfin servers have
no usable GPU. Parakeet alone was our best single system and costs little against the full ensemble on the noisy
LibriSpeech-over-film-stem benchmark (word recall 98.0 / 96.4 / 92.5 / 84.4 % vs 98.0 / 96.6 / 93.3 / 86.1 % at
SNR 99 / 10 / 3 / -3 dB, regions from mix + dialogue stem). On the CPU it runs ~40× real time on 8 threads.
The C# port matches the Python reference: same words within 0.8–1.6 % WER of each other, and byte-identical SRT
from the same words. The model (~650 MB) is downloaded on first use from a pinned Hugging Face revision and
SHA-256 checked; ONNX Runtime ships in the zip for linux-x64/arm64, win-x64 and osx-arm64, and meta.json's
`assemblies` list stops Jellyfin from trying to load the native libraries as .NET assemblies.

## Modern-tooling policy
Use current best-in-class components, chosen by benchmark on our corpus rather than habit:
- Plugin: Jellyfin 12.x (net10.0). Built against the 12.0 API with targetAbi 12.0.0.0 so it loads on every 12.x
  server; CI also compiles against 12.4. Plugins built for 10.x do not load on 12.x.
- ASR candidates: faster-whisper with large-v3 / large-v3-turbo (CTranslate2, CUDA), KB-Whisper for Swedish,
  and NVIDIA Canary/Parakeet (NeMo) multilingual models. Pick per language by WER on the corpus.
- VAD: Silero VAD (latest). Forced alignment for tight timing (WhisperX-style / CTC aligner).
- Translation: NLLB-200 / MADLAD-400, vs. a local instruction-tuned LLM (e.g. Qwen3 / Gemma 3 via vLLM or llama.cpp)
  with cue-aware prompting; benchmark with COMET/chrF on sv/es/en.
- Engine: Python 3.13 + uv, FastAPI, Docker with CUDA; GPU = RTX 3060 class (12 GB) is the sizing target.

## Language rules
**English is the pivot (decided by the user).** Every file gets English subtitles first; Swedish and Spanish are
always translated from that English, never from the original audio.
- Audio is English → ensemble (Parakeet-TDT 0.6B v2 + Whisper large-v3, each on raw mix and Demucs dialogue stem;
  per speech region the most self-consistent candidate wins). Benchmarked: clean 98.0% word recall, 10 dB 96.6%,
  3 dB 93.3%, -3 dB 86.1% (exact-reference LibriSpeech over film music/FX).
- Audio is any other language → Whisper task=translate straight to English (large-v3; turbo has no translate
  training). Open question to benchmark: translate-task vs transcribe-in-source-then-NLLB-to-English.
- Then English cues → sv and es (1:1 cue timing): Opus-MT in the built-in engine, NLLB in the GPU engine; both
  keep sound-only lines as they are and translate each dialogue turn on its own. Swedish/Spanish audio gets the same treatment, so the
  sv/es output for sv/es audio is a back-translation; consider keeping the native transcript as an option.
- Language is still auto-detected per file; the KB-Whisper Swedish model is only useful if we choose the
  transcribe-then-translate route for Swedish audio.
- Foreign-language segments inside a file (mixed dialogue): segment-level language ID, flagged in the output.
- Output naming: `Name.en.srt`, `Name.sv.srt`, `Name.es.srt` (+ `.ass`/`.vtt` optional). Marked `.asubz` tag
  option so users can tell generated from official subs; never overwrite existing human subs by default.

## "Flawless" – how we'll measure it
- Test corpus: short clips in en/sv/es, with music, overlapping speech, 5.1 audio, commentary tracks.
- Metrics: WER vs reference subs, timing offset (median/p95), hallucination count on silent/music spans.
- Gates: no output cue in non-speech VAD regions; no cue > 7 s; no repeated-loop cues; sync within ±200 ms.
- Audio-track choice: prefer original-language, non-commentary, highest channel layout; fall back by stream tags.

## Milestones
1. Engine: file → en/sv/es SRT on CLI (prove quality on corpus).
2. Engine HTTP API + job queue (one GPU job at a time).
3. Plugin: extraction, job submission, SRT writing, scheduled task.
4. Config UI, progress reporting, cancel/retry, per-library enable.
5. Packaging: plugin manifest/repo zip, engine Docker/Windows service.

## Plugin behaviour
- Scheduled task "Generate subtitles (Asubz)" (manual by default) + background auto-processing of newly added items
  (waits until the file is unchanged for 2 min and its size holds still for 30 s; in-place upgrades with the same
  file name are picked up from the update event). One item at a time across both paths.
- Missing = wanted language without a non-forced subtitle track (forced-only and untagged tracks don't count).
- Output `Name.<lang>.asubz.srt` (verified with Jellyfin's own ExternalPathParser: language set, title "asubz", not forced),
  next to the video, or in the item's metadata folder when the media folder is read-only.
- Failure memory: 3 failed attempts → skipped until the media file changes. Engine outages never count as failures;
  the scheduled run stops and the rest is retried next run.

## Open decisions
Decided: target Jellyfin 12.x from the 12.0 API; the GPU engine runs on any machine with an NVIDIA GPU reachable
from the Jellyfin server. Still open: see the notes at the end of docs/deep-dive-log.md.
