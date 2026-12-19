# Asubz – design

Goal: a Jellyfin plugin that generates English, Swedish and Spanish subtitles from the **audio** of movies and
TV shows, whatever the container/codec (mkv, mp4, avi, ts, iso-extracted, DTS/TrueHD/AAC/...).

## Architecture

```
Jellyfin server
 └─ Asubz plugin (C#, net9.0)
     ├─ Scheduled task + library-added hook  → finds items missing en/sv/es subs
     ├─ AudioExtractor      → ffmpeg (Jellyfin's own) → 16 kHz mono WAV/FLAC, picks the right audio stream
     ├─ SidecarClient       → HTTP to the Asubz engine
     ├─ SubtitleWriter      → <media>.<lang>.srt next to the file (Jellyfin picks it up on refresh)
     └─ Config page         → engine URL, languages, overwrite policy, GPU/CPU hints

Asubz engine (Python sidecar, FastAPI) – runs on the GPU box, not inside Jellyfin
 ├─ VAD (Silero)                    → segment speech, kills hallucinations on silence/music
 ├─ ASR: faster-whisper large-v3    → source language (auto-detect, per-file)
 │      Swedish: KBLab/kb-whisper-large (much better than stock Whisper for sv)
 ├─ Word-level timestamps + cue shaping (max 42 chars/line, 2 lines, 1–7 s, CPS ≤ 17)
 └─ Translation of cues (not of raw audio) to the other two languages
        NLLB-200 / MADLAD-400 (local), optional LLM backend; cue-aware so line breaks and timing are kept
```

Why a sidecar: Whisper/CTranslate2/CUDA can't sensibly live in the Jellyfin .NET process, and a typical media server
has neither the GPU nor the spare memory. The plugin stays thin and the engine can run on any GPU machine on the LAN.

## Modern-tooling policy
Use current best-in-class components, chosen by benchmark on our corpus rather than habit:
- Plugin: latest Jellyfin stable — 12.4 (net10.0, targetAbi 12.4.0.0). Plugins built for 10.x do not load on 12.x.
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
- Then English cues → sv and es with NLLB (1:1 cue timing). Swedish/Spanish audio gets the same treatment, so the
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

## Plugin behaviour (v0.2)
- Scheduled task "Generate subtitles (Asubz)" (manual by default) + background auto-processing of newly added items
  (waits until the file is unchanged for 2 min). One item at a time across both paths.
- Missing = wanted language without a non-forced subtitle track (forced-only and untagged tracks don't count).
- Output `Name.<lang>.asubz.srt` (verified with Jellyfin's own ExternalPathParser: language set, title "asubz", not forced).
- Failure memory: 3 failed attempts → skipped until the media file changes. Engine outages never count as failures;
  the scheduled run stops and the rest is retried next run.

## Open decisions (see chat)
- Jellyfin version to target: now 12.4; confirm the user's server version.
- Where the engine runs (any machine with an NVIDIA GPU reachable from the Jellyfin server).
