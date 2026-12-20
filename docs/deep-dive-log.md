# Deep-dive log

Hourly bug/improvement hunts (started 2026-12-20). Local commits only: nothing is pushed, tagged or released.

## Areas

| Run | Area | Status |
|-----|------|--------|
| 1 | Built-in speech path: LocalTranscriber, SileroVad, ParakeetTdt, Cues, NativeLoader, WAV reader | done |
| 2 | ModelStore (downloads, resume, hashes) | done |

Not yet covered: OpusMt/OpusMtTranslator/CueTranslator, SubtitleGenerator,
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

## Run 2 — model downloads (2026-12-20)

Fixed:
- **Disk space:** nothing checked free space, so a full disk surfaced only after up to 750 MB had been downloaded,
  as a vague IO error retried 4 times. Now checked up front (what is still missing, counting resumable .part files,
  plus 200 MB headroom); the job fails at once with "not enough disk space ... needs X MB, only Y MB free in <dir>".
- **Stale .part file:** a partial file left from an older revision or a broken download was resumed, failed its hash,
  and failed the whole job. Now a resumed file that does not verify is discarded and fetched again in the same job.
- **Oversized response:** a server sending a different, larger file was written to disk to the end; now cut off as soon
  as it passes the pinned size, then rejected.

Looked at, no change: Range handling when the server ignores it, stall timeout, progress, the single download gate,
the client has no overall timeout (correct for 600 MB).

Notes / ideas (not done):
- IsReady checks size only. Fine while every revision bump also changes the set's folder Key — keep doing that when
  updating a model pin (otherwise a same-size file from the old revision would be accepted).
