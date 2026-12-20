# Deep-dive log

Hourly bug/improvement hunts (started 2026-12-20). Local commits only: nothing is pushed, tagged or released.

## Areas

| Run | Area | Status |
|-----|------|--------|
| 1 | Built-in speech path: LocalTranscriber, SileroVad, ParakeetTdt, Cues, NativeLoader, WAV reader | done |

Not yet covered: OpusMt/OpusMtTranslator/CueTranslator, ModelStore (downloads, resume, hashes), SubtitleGenerator,
GeneratedStore/FailureStore, AutoProcessor/GenerateSubtitlesTask, AudioExtractor/StreamPicker, EngineClient,
AsubzController + config.html, engine server.py/pipeline.py/cues.py, packaging scripts + release workflow.

## Run 1 — built-in speech path (2026-12-20)

Fixed:
- **Lost dialogue (recall):** a whole Parakeet speech region (up to 50 s) was dropped when its text contained
  "thanks for watching" / "subtitles by" anywhere. The filter came from Whisper's short segments. A region is now dropped
  only when the junk phrase is nearly all it says (fewer than 4 other words). Same fix in the engine
  (`junk_chunk` in transcribe.py, used by parakeet.py and ensemble.py).
- NativeLoader.Ensure: a second thread could return and create an ONNX session before the first had registered the
  native-library resolver. Now a lock.
- WAV reader: chunk ids were read with ReadChars (UTF-8 decoding), which can consume more than 4 bytes for a binary id;
  now raw bytes. A data chunk before the format chunk is now rejected instead of being read unchecked.

Looked at, no change: VAD timestamp port, region cutting, TDT greedy loop, word grouping, cue timing (overlaps are
prevented by pushing the next cue's start).

Notes / ideas (not done):
- Cue timing: the 0.3 s minimum can push a cue's start after its speech has ended when two cues are very close; rare.
- ParakeetTdt.LoadVocab would throw on a malformed vocab line; the file is hash-checked, so left alone.
