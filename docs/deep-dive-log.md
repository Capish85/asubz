# Deep-dive log

Hourly bug/improvement hunts (started 2026-12-20). Local commits only: nothing is pushed, tagged or released.

Second loop (started 2026-12-21): the user allows a release after 4-5 passes of this loop. Passes so far: 12 (runs 20-31); run 32 on the user's report. Released 0.5.5.0 (pass 4), 0.5.6.0 (pass 6), 0.5.7.0 (pass 7), 0.5.8.0 (pass 8). Released as 0.5.5.0 after pass 4.

## Areas

| Run | Area | Status |
|-----|------|--------|
| 1 | Built-in speech path: LocalTranscriber, SileroVad, ParakeetTdt, Cues, NativeLoader, WAV reader | done |
| 2 | ModelStore (downloads, resume, hashes) | done |
| 3 | Built-in translation: OpusMt, OpusMtTranslator, CueTranslator | done |
| 4 | SubtitleGenerator (ProcessAsync, writing, built-in and remote flows) | done |
| 5 | GeneratedStore / FailureStore | done |
| 6 | AutoProcessor / GenerateSubtitlesTask | done |
| 7 | AudioExtractor / StreamPicker / language codes | done |
| 8 | EngineClient, AsubzController, config.html | done |
| 9 | Engine: server.py, pipeline.py, audio.py, cues.py | done |
| 10 | Packaging scripts, CI and release workflows | done |
| 11 | Plugin.cs, service registration, ItemRefresher, configuration, csproj | done |
| 12 | Engine transcribe.py, translate.py, cli.py, separate.py | done |
| 13 | Engine setup scripts, requirements, README | done |
| 14 | Second pass: regressions in runs 1-13 | done |
| 15 | End to end with real models and sample film | done, no fixes |
| 16 | Engine parakeet.py and ensemble.py | done |
| 17 | Third-party notices and licences in the zip | done |
| 18 | Test suite: silent no-op tests, test package pins | done |
| 19 | Repository hygiene, DESIGN.md | done |
| 20 | New since 0.5.2: ModelCache, LowPriority, asubz.log, Status endpoint (second loop, pass 1) | done |
| 21 | Live server log: audio stream numbering (second loop, pass 2) | done |
| 22 | Languages of existing subtitle files (second loop, pass 3) | done |
| 23 | Partly downloaded videos (second loop, pass 4) | done |
| 24 | Scheduled task work order (second loop, pass 5) | done |
| 25 | Subtitle languages across the server's library (second loop, pass 6) | done |
| 26 | Untagged audio in another language (second loop, pass 7) | done |
| 27 | Translation output on the server's disks (second loop, pass 8) | done |
| 28 | Review of this loop's code; refresh cost; settings page escaping (second loop, pass 9) | done |
| 29 | Plugin folder size across updates (second loop, pass 10) | done |
| 30 | Data folder safety; speech confidence logging (second loop, pass 11) | done |
| 31 | Media share going away mid-batch; Jellyfin's own log; remote incomplete check (second loop, pass 12) | done |
| 32 | English lines in the Swedish files; lost sentences in translation (user report, TED episode 1) | done |
| 33 | English word accuracy against official subtitles (user request) | in progress |
| 34 | Run 32's language check measured with the real model: English too close to the threshold | done |

All areas covered once (runs 1-10). Later runs: second passes, cross-cutting checks, and the open notes below.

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

## Run 3 — built-in translation (2026-12-20)

Probed the real Opus-MT models (local Hugging Face cache, nothing downloaded) with 28 typical subtitle lines.
Found and fixed (new guards in OpusMtTranslator, applied to every built-in translation):
- **Sounds became invented sentences**, mostly in Swedish: "Hmm.", "Mm.", "Ha ha ha", "♪ ♪" → "Jag vet inte." ("I don't
  know"); "AAAAAAH!" → "Jag är inte här."; "La la la…" → "Jag har inte tid."; Spanish "♪ ♪" → 22 asterisks.
  Lines that are only sounds/interjections or have no letters are now kept as they are and never sent to the model.
- **Dialogue lines lost the second speaker** in both languages: "- Where? - Here." → "- Var är du?" / "- ¿Dónde?".
  Each turn is now translated separately and rejoined: "- Var? - Här." / "- ¿Dónde? - Aquí.".
- **Invented dashes and lines** (OpenSubtitles habits): "Jesus." → "- Herregud. - Vad är det?", "Mr. Smith?" →
  "- Mr Smith? - Jag är ledsen.". A leading dash and an invented " - " turn are trimmed when the English has none.

Looked at, no change: KV-cache decoding, padding mask, batching, detokenizing, CueTranslator unit/split logic.

Notes / ideas (not done):
- Trade-off: Spanish rendered "Ow, ow!" well ("¡Ay, ay!"), now it stays "Ow, ow!" (Swedish invented a sentence for it).
  A per-language interjection map (ow→ay, hmm→mm, uh-huh→aha…) would be nicer; needs a native speaker's taste.
- Still imperfect: "No! No! No!" → "Nej, jag vill inte!" (Swedish adds meaning). A repetition-aware or beam
  search fallback could help; not measured yet. FLORES scores were not rerun (the guards only touch dash/sound lines).

## Run 4 — SubtitleGenerator (2026-12-20)

Fixed:
- **Deleted subtitles came back; metadata-folder subtitles were redone every time.** ProcessAsync re-checks what is
  missing after waiting for its turn, but that check left out the record of our own subtitles and the metadata
  folder. So a subtitle the user deleted was made again whenever another language was still missing, an outdated one
  was not replaced through this path, and on a read-only media folder a full transcription ran on every pass and was
  then discarded ("already exists"). The re-check now uses the same rules as the callers. Test confirmed failing
  before the fix.
- Deleting the temporary audio file in `finally` could throw (locked file on Windows) and hide the real error; now
  logged instead.
- Remote engine: when fetching a result failed after the job finished, the job was left on the engine; now always
  deleted.

Looked at, no change: candidate checks, stream choice, non-English skip, model download error mapping, memory check,
progress ranges, write-then-move with the metadata-folder fallback.

## Run 5 — GeneratedStore / FailureStore (2026-12-20)

Fixed:
- **Offline NAS = subtitles deleted.** The scheduled task's orphan cleanup treated "video file not found" as
  "video deleted". With the share offline or unmounted, every video looked deleted: our subtitles in Jellyfin's
  metadata folder (local disk) were deleted, and records of subtitles on the share were forgotten. A video now counts as
  gone only when its folder is there and not empty (file deleted), or its folder is gone while the non-empty folder
  above it is there (folder deleted). An empty folder (an unmounted mount point) proves nothing.
- FailureStore dropped a failure record when the file was unreachable, so items were retried after a NAS outage; kept now.
- **Unwritable data folder:** saving either store threw (disk full, permissions). That could turn a written subtitle into
  a "failure", or crash a plain skip check. Saves are now best effort; the state stays in memory.
- **Damaged JSON:** was silently replaced on the next save, losing every record. Now copied to `<name>.bad` first.

Looked at, no change: Stale/Deleted/Edited logic, hashing, ForgetDeleted, path comparison per OS.

Notes / ideas (not done):
- With the new rule, subtitles of a video whose file was deleted from an otherwise empty folder that holds nothing
  else (not even our .srt, e.g. metadata-folder subtitles) are kept rather than risk deleting on an offline share.
  Jellyfin removes its metadata folder for deleted items itself, so this should rarely matter.

## Run 6 — AutoProcessor / scheduled task (2026-12-20)

Fixed:
- **In-place upgrades waited for the manual task.** A video replaced under the same file name (Radarr/Sonarr upgrade)
  raises Jellyfin's ItemUpdated, not ItemAdded, so its now-outdated subtitles were only replaced when someone ran the
  scheduled task (manual by default). ItemUpdated is now watched too, and an item is queued when one of our subtitles
  belongs to the previous version. Other updates (metadata edits, our own refresh after writing) find nothing stale.
- **Duplicate queue entries:** a scan fires several events per item; each queued the item again and used up the burst
  allowance (20 per 30 min). Items are now queued once until processing starts.
- **Copies that keep timestamps** (cp -p, some NAS/Windows tools) looked "settled" from the first byte, so a half-copied
  file could be transcribed. The file must now also stop growing between two checks 30 s apart.

Looked at, no change: scheduled task flow (outage stops the run and marks it failed, per-item failures continue,
MaxItemsPerRun, version expansion, progress).

Notes / ideas (not done):
- Items skipped by the burst limit wait for the scheduled task, which has no default trigger. A daily default trigger
  (e.g. 03:00) would make that automatic. Changes what the plugin does unasked — user's call.

## Run 7 — audio extraction, track choice, language codes (2026-12-20)

Fixed:
- **Clipped dialogue in loud surround scenes.** The 5.1/7.1 downmix keeps the centre at full level and adds half of
  left/right, so loud passages on all three fronts reach +6 dB and were hard-clipped (measured with ffmpeg: flat
  factor 21.5 on a near-full-scale 5.1 signal). A limiter (`alimiter=limit=0.95:level=0`) after the downmix removes the
  clipping; quiet passages and the sample count (timeline) are unchanged. Same change in the engine (audio.py,
  pipeline.py). Layouts without a centre channel (quad, 2.1) were checked: ffmpeg ignores the missing FC, no error.
- **Region tags and names were not understood:** "es-419" (Latin American Spanish, very common), "en-US", "sv-SE",
  "English", "Svenska"... counted as unknown. So Asubz made a second Spanish subtitle next to an existing es-419 one, and
  the built-in engine did not see an "en-US" audio track as English. Normalize now strips region/script suffixes and
  knows the language names.
- Audio-description tracks titled "Visually Impaired", "Described Video", "Audiodescripción", "Syntolkat" are now
  avoided like commentary.

Looked at, no change: stall watchdog, stream mapping (-map 0:index), FLAC vs WAV output, error reporting.

Notes:
- alimiter is a standard ffmpeg filter; jellyfin-ffmpeg is a full build, but this was only run with the local
  ffmpeg (gyan.dev 2026-02 build), not with jellyfin-ffmpeg itself.

## Run 8 — EngineClient, controller, settings page (2026-12-20)

Fixed:
- **Busy GPU engine marked files as failed.** The job timeout counted time spent waiting in the engine's queue, so with
  several Jellyfin jobs (or another client) queued, healthy files timed out, were recorded as failures and were skipped
  after three. The limit now starts when the engine actually starts the job.
- **API key:** a key pasted with a trailing space/newline was sent as-is (rejected by the engine) or crashed the client
  with a raw FormatException. Keys are trimmed; one with control characters gives a clear configuration error.
- CPU threads setting is capped at the core count.
- Settings page: says that "Check engine" checks the saved settings (it ignored unsaved changes without saying so).

Looked at, no change: status-poll retries, 401/403/404/5xx mapping to "engine unavailable", upload timeout, admin-only
controller endpoints, HTML escaping of failure rows.

Notes / ideas (not done):
- The settings page has no per-item "retry" or "allow again" buttons (only "all"); JobTimeoutMinutes is not on the page.

## Run 9 — GPU engine server and pipeline (2026-12-20)

Fixed:
- **Wrong audio track in the engine's own extraction** (`pipeline.to_wav16k`, used by the CLI and for multi-stream
  uploads): it probed the best dialogue stream only to read its channel count, then let ffmpeg choose the stream itself.
  ffmpeg prefers the default/most-channels track, e.g. a 5.1 commentary flagged default. It now extracts the picked
  stream. Test confirmed failing before the fix.
- **Language match in `pick_stream`** compared the first two letters of the tag: "spa" → "sp" and "swe" → "sw" never
  matched "es"/"sv", so the preferred language was ignored. Now maps ISO 639-2 and region tags properly.
- API key: compared in constant time (hmac.compare_digest), and a key from the environment with a stray newline (a
  .env file) no longer locks every client out; the client's header is trimmed too.
- A dropped or cancelled upload left its partial file in the work folder forever; now removed.
- Commentary detection also catches "visually impaired" / "syntolk" titles (as in the plugin).

New: `engine/tests/` (pytest, runs without GPU or models: the heavy modules are stubbed). Run from engine/:
`python -m pytest -q tests`. Not part of the release workflow (which only builds the plugin).

Looked at, no change: job queue/cancel/prune, status/srt endpoints, SRT writer, cue builder (in step with the C# port).

Notes / ideas (not done):
- Uploads have no size limit (an authenticated client could fill the disk); left as is for a LAN engine.
- Finished jobs keep their SRT text in memory for 24 h; fine at home-server volumes.

## Run 10 — packaging scripts, CI and release workflows (2026-12-20)

Fixed:
- **CI never ran the ffmpeg tests.** GitHub's Ubuntu runners have no ffmpeg, and the audio timing (delayed audio,
  gaps) and surround-clipping tests quietly return when ffmpeg is missing, so they passed without running. Both
  workflows now install ffmpeg and set `ASUBZ_REQUIRE_FFMPEG=1`, which makes a missing ffmpeg fail the run.
- **Python code was never tested in CI:** new CI job runs `scripts/tests` (new) and `engine/tests` (run 9). The release
  workflow also runs the script tests (pytest from apt: system pip is blocked on Ubuntu 24.04).
- `package_plugin.py` accepted a malformed version ("0.5") and wrote it into meta.json; now rejected like in
  update_manifest.py (found by the new tests).

New tests (`scripts/tests`): zip holds exactly meta.json's assemblies + natives + notices + meta.json, a missing
assembly stops packaging, manifest versions are replaced and sorted numerically (0.10 > 0.5), checksum is the zip's MD5.

Not verified: the workflow changes only run on GitHub (nothing is pushed by these runs). YAML was validated locally;
the ffmpeg tests pass locally with `ASUBZ_REQUIRE_FFMPEG=1`; Ubuntu's ffmpeg 6.x should have alimiter (standard filter).

Notes / ideas (not done):
- ONNX Runtime also ships win-arm64 natives; the zip has linux-x64/arm64, win-x64, osx-arm64 only. Adding win-arm64
  grows the zip for a rare platform — user's call. Intel Macs (osx-x64) have no ONNX Runtime build at all.

## Run 11 — plugin wiring, configuration, project file (2026-12-20)

Fixed:
- **Leftover temporary audio filled the temp folder.** Extracted audio (asubz-<guid>.wav/.flac, ~230 MB for a 2-hour
  film) is deleted after use, but not when Jellyfin is stopped, restarted or crashes mid-job; those files stayed
  forever. Now removed at server start and at the start of each scheduled run: only our own file names, only older than
  12 h (a running job deletes its own file within minutes).

Looked at, no change: plugin id/pages, DI registrations (singletons + hosted AutoProcessor), ItemRefresher (single-item
refresh, alternate versions), configuration defaults, csproj (Jellyfin API pinned to 12.0, embedded assets).

Notes / ideas (not done):
- `JobTimeoutMinutes` (remote engine) is configurable in the XML but not on the settings page.
- Whether `MetadataRefreshMode.Default` makes Jellyfin pick up subtitles written to the metadata folder is still only
  verifiable in a real Jellyfin (open since v0.5.0).

## Run 12 — engine transcription, translation, CLI (2026-12-20)

Fixed:
- **Real repeated speech was cut (recall).** `_derepeat` (removes Whisper repetition loops, used for every Whisper
  chunk in the engine, incl. the English ensemble) kept at most 2 repeats, so "Go! Go! Go!" became "Go! Go!" and
  "No, no, no, no" lost two words. Whisper's loops run on for many more repeats; up to 4 are kept now and loops are
  still cut (tests for both).
- **Engine translation had none of run 3's guards.** NLLB in the engine now gets the same treatment as Opus-MT in
  the plugin: sound-only lines kept, each dialogue turn translated on its own, invented dashes/turns trimmed
  (`translate.guarded`, same rules as `OpusMtTranslator.Guarded`). Not measured on the real NLLB model (needs the GPU
  machine); the guards only touch dash and sound-only lines.

New tests: `engine/tests/test_engine_text.py` (heavy imports stubbed).

Looked at, no change: language voting (decide_language), region building, per-region best-candidate choice, CLI.

Areas table: run 12 covers engine transcribe.py / translate.py / cli.py (separate.py read, 45 lines, no findings).

## Run 13 — engine setup scripts, requirements, README (2026-12-20)

Fixed:
- **Multi-part films:** the README says they are skipped, but nothing checked for them: only part 1 (Film-cd1) was
  transcribed and its subtitle covered part one only. Items with additional parts are now skipped, as documented.
- README brought in line with runs 1-12: disk-space message, same-name upgrades, offline shares, how to run the
  Python tests, ASUBZ_REQUIRE_FFMPEG.

Looked at, no change: setup.ps1 / start-engine.ps1 (warning when listening on the network without a key, -I isolated
Python), pinned requirements.

Notes / ideas (not done):
- The GPU engine's requirements pin `onnxruntime` (CPU), so Parakeet runs on the CPU there even on the GPU machine;
  `onnxruntime-gpu` might be faster. Needs a benchmark on the GPU machine and a download — user's call.
- Engine setup is PowerShell only; a Linux GPU box would need a small shell equivalent.

## Run 14 — second pass: review of runs 1-13 for regressions (2026-12-20)

Reviewed the whole diff since v0.5.0.0 (21 files) for problems the deep-dive fixes themselves introduced.

Fixed:
- **Regression from run 8:** queue time no longer counted toward the job timeout, but nothing else bounded it, so an
  engine whose worker thread died (jobs stay "queued" forever) would block the scheduled task and auto-processing
  forever. A job not started within 24 h (`EngineClient.QueueLimit`) now counts as an engine outage: the run stops with
  a message, the engine job is cancelled, and the file is not marked as failed.

Checked, no problem found: run 6's ItemUpdated handler (cheap for items that aren't ours; our own refresh is ignored),
the queue de-duplication release, run 5's offline-share rule on large library folders (lazy enumeration), run 4's
re-check with RemoveStale, run 3's guards on Parakeet output (no dialogue dashes produced), run 7's limiter options on
older ffmpeg (alimiter `level` exists since ffmpeg 4), run 13's AdditionalParts check.

Note: TV shows deleted as a whole (show folder and season folder gone) don't count as "gone" under run 5's rule; their
metadata-folder subtitles stay. Jellyfin removes the metadata folders of deleted items itself.

## Run 15 — end to end with the real models (2026-12-20)

Ran the full .NET suite (Release) with the real models already on disk (Parakeet-TDT int8, Opus-MT en-sv / en-es; no
download) and `engine/testdata/sample.mkv`: `Full_item_run_with_the_built_in_engine_writes_all_three_languages` ran
for real (ffmpeg extract, transcription, both translations, writes, progress to 100 %, second run skips). 165/165 pass
with runs 1-14 in place.

Output read by hand: English, Swedish and Spanish cues share timing; translations correct and natural (small MT
choices only, e.g. "welcome back" -> "bienvenidos" without "de nuevo"). No fixes needed.

Not covered: the GPU engine round trip (no engine running on this machine; needs the GPU PC).

## Run 16 — engine Parakeet and English ensemble (2026-12-20)

Ran the engine's Parakeet path for real in engine/.venv (model from the local Hugging Face cache, HF_HUB_OFFLINE=1,
no download) on the English test clip: correct text and timing, same as the plugin's built-in engine.

Fixed:
- **Ensemble ignored numbers when comparing candidates.** The text normaliser kept only letters, so "It's 3 o'clock"
  and "It's 4 o'clock" counted as identical (similarity 1.0) and a number-only line matched an empty candidate. Digits
  are kept now (0.67 for that pair).
- **WAV format check was a bare `assert`**, which `python -O` removes: a wrong-format file would then be read as noise.
  Now a ValueError naming the format found.

New tests in `engine/tests/test_engine_text.py` (the ensemble one is skipped where onnx-asr/jiwer aren't installed; the
engine venv has no pytest, checked there directly).

Looked at, no change: word building from Parakeet tokens, region cut-offs (no duplicated words at region edges),
cancellation checks per region. `parakeet.transcribe_english` is only used by the benchmarks.

Not run: the full ensemble on real audio (needs Whisper large-v3 + Demucs; too heavy for this machine, GPU PC).

## Run 17 — third-party notices and licences vs what the zip ships (2026-12-20)

Fixed:
- **Licence texts were not shipped.** The zip redistributes MIT-licensed binaries (ONNX Runtime managed + native,
  Microsoft.ML.Tokenizers, System.Numerics.Tensors) and two MIT assets (Silero VAD, onnx-asr's preprocessor), whose
  licences require the licence text to accompany every copy; THIRD_PARTY_NOTICES.md only linked to them, and the
  project's own LICENSE wasn't in the zip either. The texts (and ONNX Runtime's / .NET's own third-party notices) are now
  in `licenses/` (copied from the NuGet packages in the local cache, no download) and packed into the zip with LICENSE.
  A script test fails when a new shipped assembly has no licence file.

Checked: every shipped assembly is in the notices; models are downloaded, not redistributed (their licences: Parakeet
CC-BY-4.0, attribution given in the notices and the README; Opus-MT Apache 2.0).

Note for the user: the zip grows by ~140 KB (compressed) with the notices. When package versions change, the files in
`licenses/` should be refreshed from the new packages.

## Run 18 — the test suite itself (2026-12-20)

Fixed:
- **14 tests passed without testing anything** when their models / engine / sample media / ffmpeg weren't set up (an
  early `return`), so "165 passed" overstated what was checked. They now use `[EnvFact("VAR", ...)]` and `[FfmpegFact]`
  (ConditionalFacts.cs, no new package): reported as Skipped with the variables to set. On this machine without the
  variables: 155 passed, 10 skipped (the 3 ffmpeg tests run). ASUBZ_REQUIRE_FFMPEG=1 still makes them run and fail.
- **Floating test package versions** (`xunit 2.*`, `Moq 4.*`, ...) pinned to the versions already restored, so CI
  can't pick up a different test framework or mocking library between runs (no download).

Run 15's real-model numbers stay valid: with the variables set, those tests run as before.

## Run 19 — repository hygiene and DESIGN.md (2026-12-20)

Fixed:
- **DESIGN.md had fallen behind:** it said the built-in engine writes English only (it has translated to sv/es with
  Opus-MT since v0.5), named targetAbi 12.4 (it is 12.0, built against the oldest 12.x API), credited NLLB for all
  translation, missed the size-stability check, same-name upgrades and the metadata-folder fallback, and listed
  decisions as open that were made long ago.
- **`.gitattributes`** marks the ONNX assets, test audio/media and zips as binary, so a clone with core.autocrlf can
  never alter them. (A full `* text=auto` would rewrite the line endings of most files; not done, user's call.)

Checked, fine: .gitignore keeps the venv, benchmark data (third-party licences), build output and caches out; the
largest tracked files are the two bundled ONNX assets (1.3 MB) and the test media (0.8 MB).

Note for the user: the repository stores files with mixed line endings (the warnings on every commit); normalising
once with `* text=auto` + `git add --renormalize .` is a single large, content-free commit.

## Run 20 — code added since 0.5.2: ModelCache, LowPriority, asubz.log, Status (2026-12-21)

Checked against 0.5.4.0 running on the server: each model loaded once at the start of the batch (speech 1.1 s, sv and
es 0.5 s), 67 episodes in 43 minutes, no warnings, 31 of Jellyfin's 50 threads below normal.

- **asubz.log began with a byte-order mark** (EF BB BF, seen on the server's file), and every rolled file again:
  `File.AppendAllText(..., Encoding.UTF8)` writes one into a new file. Now UTF-8 without BOM, like Jellyfin's logs.
- **A failed roll dropped log lines.** Roll and append shared one try: on Windows, while another program had asubz.log
  open without delete sharing, the rename threw and that line (and every line until the file was closed) was lost.
  Now the line goes into the current file and the roll is tried again at the next line.

Read, no findings: ModelCache (one item at a time behind the generator's gate, so no two loads of one kind race;
every Get is inside a lease, so the idle timer never drops a model in use), LowPriority (Linux sessions are created on
the lowered worker thread, so their pool threads inherit it), the Status endpoint (snapshots, cheap at 5 s polling).

## Run 21 — failures in the live server's asubz.log (2026-12-21)

- **Every video with subtitle files beside it failed (serious).** From 02:02 the server's batch failed one episode
  after another in a fraction of a second: "ffmpeg failed (-22): Stream map '' matches no streams ... '0:3'" or
  "Output file does not contain any stream". Asubz mapped the audio by Jellyfin's stream number, but Jellyfin
  numbers external subtitle files first and shifts the file's own streams up: South Park S01E02 (with .en.hi.srt
  and .sv.srt) has its audio at 3 in Jellyfin and at 1 in the file, so ffmpeg got a stream that doesn't exist;
  Futurama S01E02 (three .srt files) got 4, a subtitle stream. Episodes 1 mostly had no .srt files, which is why the
  batch first looked fine. Now `StreamPicker.FileIndex` turns Jellyfin's number into the file's (count the external
  entries listed before the file's first stream; none when they are listed after, as older Jellyfin did). Test with
  real ffmpeg reproduces the server's error before the fix.
- **Those failures would have become permanent skips** after 3 attempts. `FailureStore` now drops, when it loads,
  any failure with that ffmpeg signature, so the affected videos are retried after the update.

Open (needs a look at Jellyfin's data): Futurama S01E02 has .en.srt, .sv.srt and .es-MX.srt, yet it was a candidate
for Spanish. Either Jellyfin gives the es-MX file no language, or another language was missing. Check after the
update whether it gets an .es.asubz.srt next to the existing es-MX one.

## Run 22 — subtitle files Jellyfin gives no language (2026-12-21)

Settles run 21's open question with a read-only look at the server's jellyfin.db: Futurama S01E02's
`.es-MX.srt` is stored with Language NULL and Title "es-MX". Jellyfin doesn't know the tag, so the file didn't count
as Spanish and Asubz made a second Spanish subtitle beside it. The library has 545 `.es-MX.srt` files; 4 duplicates
were already made (Behind Her Eyes S01E01-04, `.es.asubz.srt` next to `.es-MX.srt`) before run 21's bug stopped the
rest from getting that far. Left in place: they are the user's to delete.

- **Fix:** for an external subtitle with no language, `Missing` reads the language from the file name after the
  video's name (`SubtitleNaming.FromFileName`: "es-MX", "es-419.forced", "hi.sv_SE"; the video's own name never
  counts, so "The English Patient.srt" stays untagged).

Same database query confirmed run 21: external subtitles have indexes 0-2 and the file's video and audio 3 and 4.

## Run 23 — partly downloaded videos (2026-12-21)

The live log's one odd result, "Naruto - 093: 2 English cues in 0 s", is a truncated download: 37 MB, 23:36 in the
header, 54 s of audio actually in the file (ffmpeg: "File ended prematurely", exit code 0). Asubz wrote a two-line
Swedish and Spanish subtitle for it, and would have kept it as current.

- **Fix:** the built-in path compares the extracted audio with Jellyfin's run time and skips the video when less than
  half is there and over two minutes are missing ("the file looks incomplete: 0:54 of audio in a 0:23:36 video").
  The skip is tied to the file's size and time, so a complete download replacing it is processed. The remote engine
  path doesn't decode the audio and has no such check.

Not changed: the existing Naruto 093 .sv/.es.asubz.srt stay; they are replaced as stale when the file is replaced.

## Run 24 — the scheduled task's order (2026-12-21)

The server was still on 0.5.4.0 at this pass (307 wrong-stream failures by 06:17; 0.5.5.0 fixes them).

- **The backlog ran in database order:** episode 1 of every series, then episode 2 of every series, and so on (the
  log shows all the S01E09s together). Something added today waited behind ~49 hours of backlog, and a per-run limit
  took an arbitrary slice. Now newest additions first (by the day added), then by path, so a season goes episode by
  episode. README notes it.

Noted, not changed: the wrong-stream failure cleanup (run 21) runs at every start, so a video that really fails with
that ffmpeg message (Futurama S01E09: "invalid as first byte of an EBML number", a damaged file) is retried three
times after each Jellyfin restart. Each attempt fails within a second; not worth more code.

## Run 25 — subtitle languages across the whole library (2026-12-21)

Read-only count over the server's jellyfin.db (8,473 external subtitle files): besides the 544 `.es-MX.srt` stored
with no language (run 22), all 166 files Jellyfin lists as Hindi are `.es-MX.hi.srt`, hearing-impaired Spanish:
Jellyfin can't read es-MX and takes "hi" for Hindi. Run 22's fix only looked at files with no language, so these
still counted as no Spanish and would get a second Spanish subtitle.

- **Fix:** an external subtitle whose stored language isn't en/sv/es is read from its file name too
  (`es-MX.hi` → es). A real Hindi file (`.hi.srt`) stays Hindi.

Duplicates already made, all before this fix and left for the user: Behind Her Eyes S01E01-06, `.es.asubz.srt` next to
`.es-MX.srt`. Server still on 0.5.4.0 at this pass (351 wrong-stream failures since 00:59).

## Run 26 — untagged audio that isn't English (2026-12-21)

5,086 of the library's audio tracks have no language, and the built-in engine takes those as English. Two Swedish
shows on the server are like that: Springfloden ("und") and The Truth Will Out / Det som göms i snö (no tag). They
only failed so far because of run 21's bug; with 0.5.5+ Parakeet would turn the Swedish into English-sounding
nonsense, translated to sv/es (the Naruto fragment in run 23 shows what that looks like). Jellyfin's metadata gives no
original language (OriginalTitle = Name, no production locations).

- **Fix:** for untagged audio, a language word in capitals in the release name (file name or the two folders above:
  SWEDISH, DANISH, GERMAN, ...) marks it as not English and the item is skipped like tagged foreign audio. Not when
  followed by SUBS, not NORDiC (English with Nordic subtitles), not title-case words ("Swedish Dicks"). Over the whole
  library it matches 21 videos, all really Swedish (Springfloden, Sune's Summer); no false positives.

Open, needs the user's OK: release names don't help The Truth Will Out ("Det.Som.Goms.I.Sno.S01E01.mkv"). A real fix
is a confidence check on Parakeet's output (mean probability of the emitted tokens is low on non-English speech),
which needs calibrating on real audio with the model files (~650 MB, on the Jellyfin server).

## Run 27 — what the translations on disk look like (2026-12-21)

Measured the 1,244 .asubz.srt files on the media disks (E:\TV, D:\MOVIES; the server reads them over SMB): timing is
clean (no overlaps, 41 cues under 0.7 s, 3 over 7.5 s). Comparing 49,646 translated cues with their English cue:

- **Runaway translations (0.24 % before counting the subtle ones):** loops ("nej" twenty times for eight "no"s,
  "no sé, no sé, …"), a copied untranslatable name or song line with a stock sentence added ("Donald!" → "Donald, jag
  är här.", "Werner Spitz. Jag är här för att träffa dig.", a trailing invented word after romanised Japanese), and an
  EU regulation in Swedish for a line of Japanese. Nearly all on songs and foreign phrases in English audio (anime).
- **Fix:** `OpusMtTranslator.Tame` (and `tame` in the engine, same tests): back-to-back repeats of a word or 2-3-word
  phrase are cut to one more than the English has (three is always fine); an output that starts with the English and
  adds to it, or is over 2.5x + 20 characters longer, gives the English back. Replayed on all 49,646 pairs: ~1,030
  cues change, every sampled one for the better; no ordinary English line was reverted.

Existing files keep their bad cues (they count as current); they would only be redone if deleted and forgotten.

## Run 28 — second look at this loop's own changes (2026-12-21)

Server still on 0.5.4.0 (now in season 2 of most series).

- **Run 21's failure cleanup ran at every start** (noted in run 24): now once, marked by `failures.stream-fix` in the
  shared data folder (`plugins\Asubz.Plugin`, the same for every version, so the old failures are found).

Checked, no change: `FileIndex` subtracts the external entries before the file's streams rather than using the first
internal index, so a file stream Jellyfin leaves out (attachments) doesn't shift it; Chappelle's Show S02E13 maps
"stream 0" correctly (its audio is the file's first stream). `ItemRefresher` uses MetadataRefreshMode.Default, which
reruns only providers whose files changed, so a refresh per item costs no internet lookups. The settings page escapes
every path, error and log line. Live skip reasons are all tagged foreign audio (nor 21, dan 20, swe 7, fra 2).

## Run 29 — what updates leave in Jellyfin's plugins folder (2026-12-21)

On the server: Asubz_0.5.4.0 (running) is 127 MB, 106 MB of it ONNX Runtime for linux-x64, linux-arm64 and
osx-arm64; Asubz_0.5.3.0 (22 MB, meta "Deleted": Jellyfin removed what it could, the loaded native runtime stayed)
and Asubz_0.5.2.0 (2.4 MB, no meta.json) are leftovers of earlier updates. Each update on Windows leaves one more.

- **Fix:** `PluginFolders.Tidy`, run in the background at start-up: removes `runtimes/<other rid>` from the running
  version's folder (only when this machine's runtime is there), and older `Asubz_<version>` folders with no meta.json
  or with status Deleted/Superseded and name Asubz. Only for a real install folder (`Asubz_<version>`), never a build
  output. Logged in asubz.log with the space freed. Expected on the server: ~106 MB + ~25 MB at the next start.

Trade-off noted: a plugins folder moved to a machine of another platform (a Docker volume moved from x64 to arm64)
would then lack its runtime until Asubz is reinstalled; the built-in engine says so in its error.

## Run 30 — data folder safety, and measuring for a "not English" check (2026-12-21)

- The data folder `plugins\Asubz.Plugin` (834 MB of models, generated.json, failures.json) sits next to the version
  folders run 29 tidies. Its name doesn't match `Asubz_<version>`; the test now asserts it is never touched. The models
  folder holds exactly one copy of each model (Parakeet 622 MB, en-sv 101 MB, en-es 110 MB).
- **Confidence logged per video:** the decoder now keeps each emitted token's probability (softmax over the
  vocabulary), and the "English cues" line ends with the mean, e.g. "(6 threads, confidence 0.912)". Cost: one softmax
  over ~1,025 logits per emitted token. Purpose: run 26's open item (Swedish audio without a tag or a release-name
  hint, such as The Truth Will Out) needs a threshold; once the server runs this version, its own log gives the values
  for English episodes and for the Swedish ones, without copying the models here.

## Run 31 — share outages, Jellyfin's view, the GPU engine path (2026-12-21)

- **Media share gone mid-batch** (the media host .8 bluescreened on 2026-12-20): checked, fine. `ProcessAsync` starts
  with `IsCandidate` (File.Exists), so the remaining items are passed over without a failure; the one item caught
  mid-extraction gets a failure stamped with size -1, which resets when the file is back.
- **Jellyfin's server log** (20-21 Dec) has no warning about any Asubz subtitle; its only Asubz lines are the
  update leftovers ("Unable to delete Asubz_0.x", and two "Failed to load assembly" from 0.4.0/0.5.1 before the
  .native naming), which run 29's tidy-up removes.
- **Partly downloaded videos on the GPU engine path:** run 23's check covered only the built-in engine. The
  extracted FLAC's length is now read from its STREAMINFO header (`Flac.Seconds`) and checked the same way before the
  upload. Test with real ffmpeg: a 3 s video whose run time says 24 minutes is skipped, not sent.

## Run 32 — "English subs among the Swedish ones", and accuracy (TED: The Animated Series 1x01) (2026-12-21)

**English lines.** Of 76,481 translated cues next to an Asubz English file, 12,695 equal the English. 12,385 of them are
One Piece (up to 40% of an episode) and Naruto: Japanese audio with no language tag (`und` or none), which the
English-only model writes down as English-looking gibberish ("Oashino Okokuni, Shitoshizukuno"); Opus-MT copies such
lines unchanged (run 31's Tame also gives the source back). The rest are interjections ("Mm-hmm.", "Oh."), kept on
purpose. Fix: `LanguageCheck` scores the transcript (share of words the model spelled with 4+ tokens / 0.20 + share of
capitalised words mid-sentence / 0.12) and skips the video at 1.5 or more. Measured with the model's own 1,024-token
vocabulary on this library: Asubz English transcripts 0.63-1.14, the 302 Japanese ones 1.86-6.40. Needs 150 words.
The score is logged per video ("foreign score") so the threshold can be checked on the server.

**Lost sentences.** TED 1x01's Swedish file, set against the episode's own English track: recognition is close, but
"Go for the meats! The meats are the win!" became "Köttet är seger!", "Was I close? I feel like I was close this time."
lost its first sentence, "Ah, sweet!" vanished. Measured on all Asubz files with their English transcript: a sentence
unit holding one sentence keeps a median 100% of its words in Swedish and Spanish; holding two or more, 67-75% (sv) and
81-85% (es), and 42-54% of such units in Swedish lose more than 30%. Opus-MT is trained on one subtitle line at a time
and drops a sentence from longer input. Fix: `Sentences` splits each turn into sentences (not after titles like "Dr."
or initials like "C.A.R.L.", only before a capital or digit) and each is translated alone, in the plugin and the
engine. Not yet measured against the real models here (they are on the server).

Already made files keep both problems until they are made again.

## Run 33 — catching every word: a benchmark against official subtitles (2026-12-21)

`AccuracyBench` (test, run by hand) transcribes clips with the plugin's own recogniser and `TranscribeOptions`; a local
scorer aligns the words with the official English subtitle of the same 12 minutes (2:00-14:00) and counts the share
of its words found (recall), the share of ours that it has (precision), and its lines with nothing found. Nine shows:
Family Guy, Futurama, Superstore, Slow Horses, Succession, Landman, True Detective, Rick and Morty, TED. Official
subtitles are condensed ("gonna" for "going to", lines trimmed), so 100% is out of reach; the numbers compare settings.
About 2.5 minutes for all nine clips at 6 threads.

| setting | recall | precision | lines missed |
|---|---|---|---|
| shipped (VAD 0.3) | 89.3% | 94.4% | 79 |
| **VAD 0.15** | **90.4%** | 94.5% | 56 |
| VAD 0.10 / 0.05 | 90.5% / 90.5% | 94.5% / 94.2% | 59 / 57 |
| VAD 0.15 + pad 0.8 s | 90.4% | 94.6% | 53 |
| min speech 100 ms; chunks 15 s | 89.5%; 89.5% | 94.4%; 94.2% | 74; 78 |
| VAD 0.15, centre channel only (5.1) | 90.8% | 94.5% | 57 |
| VAD 0.15, centre + 0.25 L/R | 90.3% | 94.6% | 57 |
| VAD 0.15, dynaudnorm / speechnorm | 90.4% / 90.0% | 94.5% / 94.7% | 62 / 66 |

What was missed: shouted lines over action and music (Slow Horses' airport chase: "Move, move, move!", 62% recall)
and quiet asides (True Detective: "You take the log. Yes, sir." peaks at VAD 0.27, below the old 0.3; 12 dB louder it
is found, but evening out the level over the whole clip helps nothing overall). Interjections ("Whoa!", "Haa-haa")
make up much of the rest.

- **Kept:** VAD threshold 0.15 in the plugin and in the engine's Parakeet path.
- **Centre channel, with a fallback:** centre only is +0.4 points (90.8%; Slow Horses 64 → 70%, Succession 92 → 93%,
  TED and Landman -0.5). Over 45 shows' 5.1 tracks (2 minutes each) the centre was never more than 10 dB under the
  front pair. The built-in engine now gets surround as two tracks (centre; front pair at half level); `ReadDialogue16k`
  uses the centre unless it is more than 20 dB under the front pair (quad, fake upmixes), then the old mix with peaks
  held at 0.95. The GPU engine still gets the old mono mix. asubz.log says which was used.

Second round (centre channel, VAD 0.15; song lines (♪) left out of the reference from here on, so dialogue only):
91.6% recall. Slow Horses' shouted lines are found by the VAD (peaks 0.64-0.88), but the recogniser drops them in a
short chunk, while the whole 12 s at once gives "Move, move, move, move!". More context did not help overall:
min chunk 4 s / 8 s 91.6% / 91.6%, merge gap 2 s 91.6%, chunks up to 40 s 91.7% (all within noise). The chunking is
not what limits recall now; the model is (int8 encoder, greedy decoding).

Follow-up bug check on the centre-channel change: surround now goes to the built-in engine as two 16-bit tracks,
~690 MB of temp audio for a 3-hour film (was ~345 MB), and nothing checked the temp drive's free space; a full drive
would fail ffmpeg part-way, count as a failure for the film, and starve Jellyfin's own transcodes meanwhile. Now
`TempShortfall` checks before extraction (both engines; unknown run time counts as 3 hours, plus the 200 MB margin the
model downloads keep) and stops the run with the reason on the dashboard, without a failure recorded.

## Run 34 — the language check, measured with the model's own token splits (2026-12-21)

Run 32 calibrated `LanguageCheck` with a greedy longest-match spelling over the model's vocabulary. The benchmark
now logs the score the plugin computes from the decoder's real tokens, and it runs higher: the nine English clips
0.88-1.43 (Slow Horses 1.43, Futurama 1.06, TED 1.07), against the 1.5 threshold released in 0.5.11.0. A
name-heavy English drama could have been skipped as "not English". Japanese (five One Piece episodes from three
release groups, Naruto Shippuden 287): 4.16-6.43. Swedish (The Truth Will Out S02, tagged swe so skipped by tag anyway):
only 100-120 words in 12 minutes, too few to score.

The model's mean token confidence (run 30's log value) separates better: English 0.934-0.983, Japanese 0.61-0.70,
Swedish 0.65-0.68. Now: not English when the score is 2.5 or more, or when the confidence is under 0.80 over at
least 100 tokens. 0.5.11.0 should not stay the newest release with the 1.5 threshold.

False-alarm check of 0.5.12.0's thresholds on hard English (12 minutes from 5:00, centre channel for 5.1):

| clip | confidence | score |
|---|---|---|
| Elvis concert film (2025) | 0.954 | 0.77 |
| Norsemen S01E01 (Norwegian accents) | 0.948 | 0.59 |
| MobLand S01E01 (British) | 0.930 | 1.17 |
| Outlander - Blood of My Blood S01E01 (Scottish) | 0.918 | 1.00 |
| Under Salt Marsh S01E01 (Welsh) | 0.936 | 0.90 |
| Jersey Shore S01E01 (shouting, untagged) | 0.951 | 0.77 |
| Mike Tyson Mysteries S01E01 | 0.958 | 0.96 |

Lowest confidence 0.918 (floor 0.80), highest score 1.17 (threshold 2.5): no false alarm.

## Run 35 — subtitle timing against the official subtitles and the audio (2026-12-21)

On the nine benchmark clips, the first matched word of each official line starts a median -0.32 to +0.48 s after
that line (7 of 9 shows +0.07 to +0.48; TED, whose embedded track is from the same release, +0.32). Against the audio
itself, words after a pause of 0.6 s start a median 0.02-0.12 s before the sound energy rises (276 words, every show):
the word times are right. The difference is the official tracks' reading lead-in (~0.2-0.3 s before speech); Asubz
starts a cue 0.02 s before its first word (`CueBuilder.Lead`). Not changed: a longer lead is a style choice, left
for the user. User: yes; Lead is now 0.20 s in the plugin and the engine.

## Run 36 — "Jellyfin on the server is slow": every subtitle written re-scanned the whole movie library (2026-12-21)

Server (still on 0.5.4.0) at 21:3x: CPU 18%, 10.8 GB free, disk idle, but Jellyfin's log had 26,000 metadata-provider
runs for movies in the 20:00 hour. Each time Asubz wrote a subtitle into a movie's folder, Jellyfin's folder watcher
logged "\\192.168.1.8\MOVIES will be refreshed" one minute later (18:26:34 → 18:27:34, 19:04:18 → 19:05:18,
20:17:34 → 20:18:34, 20:32:09 → 20:33:09, 20:36:18 → 20:37:18, 20:50:02 → 20:51:03; CAM-TS 21:19 → 21:20) and
re-validated the whole library: ~690 films per write, ffprobe over the network share, and chapter extraction
for the same seven films every time. A movie in its own folder has no folder item of its own, so the watcher refreshes
the library root. Fix: `SubtitleGenerator` reports each write to `ILibraryMonitor` (begin, then complete with
refresh=false), as Jellyfin's own subtitle downloads do; `ItemRefresher` already refreshes just the item.

Also seen: Jellyfin restarted in-process at 21:24 ("Failure while stopping the server"; the process start time stayed
13:21) and has thrown "Cannot access a disposed object: MemoryPool" in Kestrel since (9 times by 21:38): a full restart
of the Jellyfin process clears that. Asubz 0.5.4's scheduled task had run 8 hours (~2.3 cores at below-normal priority).


## Run 37 — the server ran 0.5.2.0 after a restart; deletions also re-scanned the library (2026-12-21)

After Jellyfin's in-process restart at 21:24 the server's log says `Loaded plugin: "Asubz" "0.5.2.0"` (and again at
22:12), with "Unable to delete Asubz_0.5.10.0" just before. Asubz_0.5.2.0 held only its four DLLs, no meta.json and no
runtimes: an earlier start-up tidy-up had deleted the folder file by file, and `Directory.Delete` removed meta.json and
the runtimes before failing on the still-loaded Asubz.Plugin.dll. Jellyfin treats a plugin folder without meta.json as a
plugin to load, so a removed version came back. Fix: the tidy-up deletes Asubz.Plugin.dll first and touches nothing else
when it can't (still loaded); the folder goes at the next start. Test with a locked DLL.

Also: the subtitles Asubz deletes itself (an old one after the video was replaced, and leftovers whose video is gone,
removed in bulk when the scheduled task starts) are now reported to Jellyfin's folder watcher like the writes (run 36),
so they don't make it re-scan the whole library either.

## Run 38 — Jellyfin's in-place update loaded 0.5.2.0 again; full precision measured (2026-12-21)

23:09: Jellyfin's "Update Plugins" installed 0.5.14.0 and restarted in place. It couldn't delete 0.5.13.0 (its DLL was
still loaded; the attempt removed its runtimes), the 0.5.14.0 folder was gone afterwards (no log line says why), and
Jellyfin loaded the leftover Asubz_0.5.2.0, giving it a fresh "Active" meta.json. That folder has no native runtime, so
Asubz did nothing from then on. 0.5.14's tidy-up only removed older folders marked Deleted/Superseded or without
meta.json, so it would have kept this one. Now every older Asubz folder goes (Jellyfin loads one version per plugin).
The server itself needs the stale folders removed with Jellyfin stopped.

Accuracy (nine 12-minute clips, new fair score `score2.py`: fillers left out, gonna/going to, numbers and split
compounds count as equal): int8 93.54%, full-precision encoder 93.58%: no gain, not shipped. A cast-name respelling
prototype (character names from tvshow.nfo) made 7 changes, mostly wrong (Boy→Bob, God→Good), and missed Jerry→Gerri:
shelved. Slow Horses (71%) is a shouted airport chase over radio and alarms.

Whisper large-v3 (GPU engine path without Demucs, RTX 3060, 30-108 s per 12-minute clip): fair recall 93.72% vs
Parakeet int8 93.54%, but the errors differ (Slow Horses 75.1 vs 71.1, Succession 91.8 vs 94.9). Words at least one of
the two gets right: 95.50% (both: 91.75%), the ceiling for combining them word by word.

## Run 39 — review of the 0.5.13/0.5.14 changes; first two-model merge (2026-12-22)

Server after the repair: 0.5.14.0 loaded, no errors, idle by design (the "Generate subtitles" task has no schedule;
the manual run was cancelled at 21:24). Reviewed every change since 0.5.12.0: the folder-watcher calls are safe
(Jellyfin keeps ignoring a reported path for 45 s after "complete"), per-job .tmp cleanup already exists (none left on
the three shares), and a missing native runtime already stops the run as "engine unavailable" instead of failing
files. Removed an unused helper.

Merge prototype without confidences (Parakeet words, plus Whisper's words where Parakeet has none): recall
93.54 → 94.11%, but precision 94.34 → 93.75%: the added words are as often wrong as right. A useful merge needs both
models' word probabilities to choose between them.

## Run 40 — confidence merge of Parakeet and Whisper: 93.5 → 94.5% (2026-12-22)

Both models now give a confidence per word (Parakeet: the lowest token probability in the word, new `Word.Prob`;
Whisper: faster-whisper's word probability). Merge (`.bench/acc_fc/cmerge.py`): align the two word sequences; agreement
→ keep; different words → the higher mean confidence; Parakeet-only words → keep; Whisper-only words → keep if their
mean probability ≥ 0.7. Fair recall 93.54 → 94.45%, precision 94.34 → 94.41%. A 36-point grid around it stays between
94.4 and 94.6%, and every clip gains over Parakeet alone (Futurama 95.0→95.3, Rick and Morty 94.2→95.6, Succession
94.9→95.8, True Detective 88.4→89.3, Slow Horses 71.1→74.8); on four clips the merge beats both models.

It needs Whisper, so it belongs in the GPU engine: run Parakeet (ONNX) next to Whisper there and merge per speech region.

## Run 41 — timing rules under random input; translation length (2026-12-22)

Server: idle (no task running, no new items), no errors. New test: 3,000 random word sequences (quick runs, long pauses,
very short and very long words) through the cue builder with the 0.2 s lead-in: cues never overlap, never end before
they start, and the first never starts after its word. Opus-MT cuts input at 510 tokens, but each request is one
sentence of one cue (at most ~84 characters), so nothing is lost.

## Run 42 — warn when Jellyfin loads an older Asubz than the one installed (2026-12-22)

Jellyfin's PluginManager (master): at start-up it sorts each plugin's folders by version; if the newest loads it deletes
the older ones itself (failures are marked Deleted), and if the newest fails (Malfunctioned, NotSupported, too new an
ABI) it falls back to the next older one. A newest folder is only deleted when its meta.json says Deleted (e.g. a
dashboard uninstall that couldn't remove it): the likeliest way 0.5.14.0 vanished on 2026-12-21, unconfirmed.
Last night the server ran 0.5.2.0 for an hour with nothing in asubz.log. Now the start-up tidy-up also looks for a newer
Asubz folder with its DLL that isn't marked Deleted and logs a warning naming both versions, the newer one's status,
and the fix (restart the Jellyfin service). Newer folders are never touched.

## Run 43 — one failing version no longer skips a film's other versions (2026-12-22)

Server: still 0.5.14.0 (Jellyfin's plugin update hasn't run), idle, no Asubz errors. Read the new-item processor:
items are queued once, wait for the file to settle and stop growing, and then each version of the film is processed
(1080p and 4K shown as one movie). An error in one version escaped the loop over versions, so the remaining versions
were skipped without a word; the scheduled task and "Generate now" already caught errors per version. Now each version
is caught on its own (an unavailable engine still stops the item). No unit test: the loop waits the real 2.5-minute
settle time; covered by the build and the existing suite.

## Run 44 — scheduled task reviewed, nothing to fix (2026-12-22)

Server unchanged (0.5.14.0, idle). The task builds its list once (newest additions first), catches errors per item
and stops the run on an engine outage. A video deleted during a long run fails the candidate check (file must exist)
and is skipped without counting as a failure; a video skipped as not English, silent or incomplete is recorded
permanently, retried only when the file changes (so a finished download gets its turn), not re-transcribed every run.

## Run 45 — audio choice reviewed; 108 nonsense subtitles left from 0.5.4 on untagged Japanese audio (2026-12-22)

StreamPicker: tagged tracks are handled well (English preferred over a default dub, commentary last). Untagged anime from
fansub groups carries no language word in its name; group tags can't be used as a rule ([yibis], [K-F], [Vegapunk] …
and "[bitsearch.to]" on Fallout, an English show), so these still rely on the language check after transcription.
Sample audio tags: yibis/HorribleSubs(One Piece)/Nakama-Fansubs jpn (skipped before transcription), K-F und,
Hatsuyuki/Vanillapunk/Vegapunk none.

On the share: 35 Naruto Shippuden episodes and "[Naruto-Kun.Hu] Naruto - 120" have untagged Japanese audio and Asubz
subtitles made by the server's 0.5.4.0 on 2026-12-21 (13:46–21:23, after the first cleanup): 108 files of phonetic
Japanese ("Masamano Saibo Isha Guna Di Kenba Oto not…"). Current versions skip such videos, but never re-check a video
that already has subtitles. Naruto (186) and One Piece (72) Asubz files all belong to English-tagged audio.

## Run 46 — old gibberish subtitles found by their text and cleaned up at task start (2026-12-22)

Run 45's audit went by audio tags, and that was wrong: all 24 "[K-F] One Piece" episodes with Asubz subtitles have
audio tagged English (aac, eng), yet the speech is Japanese and the text is gibberish ("Kimio Yobukato mote atogolo
daio."). Text-only score (share of capitalised words mid-sentence, not "I", at least 150 such words) over every
.en.asubz.srt on TV and MOVIES (88 files): real English 0.037-0.090, gibberish 0.162-0.582; the hard-English bench clips
(Elvis, Norsemen, Outlander, MobLand, Tyson, Jersey Shore, Salt Marsh) at most 0.067, the nine accuracy clips at most
0.065, the Japanese clips 0.42-0.55. Threshold 0.13.

At the start of each scheduled run Asubz now reads its own unchanged English subtitles; one that scores as gibberish
is removed with its unchanged Swedish/Spanish translations, and the video is recorded as not English so it isn't
redone. Edited files are never touched. The server's generated.json lists the affected files (38 Naruto Shippuden,
1 Naruto, the K-F One Piece ones), so the next run on this version clears them: 180 files on the share now.

## Run 47 — the shipped text check run over the real library (2026-12-22)

`TextScoreBench` (env-gated) runs `LanguageCheck.TextScore` as shipped over every .en.asubz.srt on TV and MOVIES:
exactly the 60 files the Python measurement called gibberish are flagged (36 Naruto, 24 K-F One Piece), none
elsewhere, none too short to judge. The highest real English, "A Couple of Lies" S01E01 at 0.090, owed most of it to
"I'm", "I've", "I'll"; these now count like "I" (ignored): real English at most 0.077, gibberish 0.152 and up, the
same 60 flagged. The threshold stays 0.13, nearer the gibberish: a miss leaves a file as it is, while a false alarm
would remove good subtitles and mark the video as not English.

Live (server on 0.5.14.0, 2026-12-22): "Avengers - Doomsday" arrived in CAM-TS at 09:48 (Jellyfin re-scanned that
library once, for the new file), Asubz made en/sv/es by itself in about 4 minutes (107 s transcription, ~30 s per
translation) and wrote at 09:55:18; no library-wide re-scan followed. The run 36 fix works on the real server.

## Run 48 — a model that won't load stops the run instead of failing every video (2026-12-22)

Server: still 0.5.14.0; two MOVIES re-scans at 11:52/11:55 with no Asubz write near them (another cause). Model
download reviewed: resume by HTTP Range, size and SHA-256 checked, a stall becomes a TimeoutException and resumes
(tested). Gap: at load only the sizes are checked, and a load error from ONNX Runtime (a damaged file of the right
size) wasn't an "engine unavailable" error, so it counted as a failure of each video; three runs of that would have
marked the whole library as failed. Now a model that won't load (OnnxRuntimeException, InvalidDataException,
FormatException) stops the run; its files are checked against their SHA-256, damaged ones are removed (downloaded
again next run), intact ones kept (no fresh 650 MB download every run for another cause). Same for the translation
models.

## Run 49 — sentences Opus-MT cut down to their first clause (2026-12-22)

Server: still 0.5.14.0, idle. Compared the en/sv/es of "Avengers - Doomsday" (986 cues each): no empty lines, a
handful of near-copies (names and "No, no, no"; fine), but some long lines came back as a short summary, e.g. "We
ain't got no more bourbon though, I can tell you that." → "Vi har inte mer bourbon." Now a sentence of 8+ words with a
comma whose translation has under 45% of its words is translated again clause by clause (clauses of 3+ words), joined
with commas (later clauses lowercased unless they start with a name), and kept only when it holds more of the text.
Same in the GPU engine's guard. On the whole film with the real models: sv retried 4 clauses for 2 sentences, both
better ("Vi har inte mer bourbon, det kan jag säga dig."; "Nu är det minnesvalven, glöm det, det är borta."); es none.
Cost: one extra small batch per film. Note: int8 Opus-MT output depends on how lines are batched, so a line can come
out a little differently between runs with another batch size; scoring must use the shipped batching.

## Run 50 — translated lines that ran over the line limit (2026-12-22)

Server: still 0.5.14.0, idle. Layout of all Asubz subtitles on CAM-TS and MOVIES: English never over 42 characters
a line, but 492 Swedish and 976 Spanish lines were. Cause: `CueTranslator.Split` dealt the translated words out to
the cues by word count in proportion to the English cue lengths, ignoring word lengths and whether a share fits two
lines. Now a small dynamic program picks the cut points: lengths follow the English cues in characters, a part that
can't fit two lines of 42 costs heavily, and a cut after punctuation is slightly preferred. Same in the GPU engine
(parity cases updated). "Avengers - Doomsday" with the real models (same translations, only the split differs):
lines over 42: sv 24 → 10, es 52 → 22 (the rest are single cues whose translation is longer than two full lines);
cues ending at a pause sv 91.7 → 92.7%, es 90.8 → 92.1%; reading speed unchanged (p95 23 / 25 chars/s).

## Run 51 — release 0.5.18.0 (2026-12-22)

Fuzz test for the new split (3,000 random units, 1-120 words, 1-8 cues): every word kept in order, the right number
of parts, none empty when there are enough words; the largest searched unit (400 words, 40 cues) splits well under
2 s. Released 0.5.18.0 with runs 48-50: a model that won't load stops the run (damaged files removed), cut-down
translations retried clause by clause, translations split over cues by characters within two lines.

## Run 52 — phrases Parakeet skips inside a long chunk (2026-12-22)

Server: 0.5.18.0 loaded cleanly after the user's update; the user's task run removed exactly the 180 gibberish files
(60 videos), all 28 real English Asubz subtitles still there, no warnings. Accuracy: the misses of the shipped setup
(8 clips, Slow Horses aside) are about 29% near-spellings (names), 28% other words, 43% dropped words, many of them
stammers the reference keeps ("i i", "i mean i mean"). Of the 4+ word drops, some are reference junk (laughs, an
addic7ed credit), some the model can't hear at all even on the raw audio (True Detective's faint "You take the log",
shouted "Santa Claus is coming"), and some it skips only inside a long chunk: Landman's "How best to put this?" sits in
a 31 s region, missing there, heard when those 5 s are given alone. New: a hole of 0.8 s or more in a chunk's words
where the VAD's mean probability is 0.5 or more is transcribed again on its own, from the word before to the word
after, keeping only words inside the hole (`TranscribeOptions.HoleMin/HoleVad`). Bench (fair recall / precision):
off 93.54 / 94.34; 1.0 s 93.69 / 94.29; 0.8 s 93.71 / 94.29 (shipped); 0.6 s with VAD 0.4 93.73 / 94.08 (adds "La la",
"Mm", "to to"). No clip worse; Futurama, Landman, Rick and Morty, Superstore, Slow Horses better. About 1 s more per
15-22 s clip. Same in the GPU engine's Parakeet path (VAD probabilities from faster-whisper's Silero model).

## Run 53 — translating from the video's own English subtitles (2026-12-22)

Server: the user's task run is going well (29 files in 35 min, no warnings). It showed that a video with English text
subtitles in the file (What We Do in the Shadows S06: subrip "eng" and "eng SDH") still had its audio transcribed and
the transcript translated to Spanish. New (built-in engine, setting "Translate from existing English subtitles", on):
when English is present and only translations are missing, the best English text subtitle (in the file or beside it;
not forced, not ours, not image-based; without SDH first, then the default track, then one in the file) is read
(ffmpeg for a track in the file or an .ass/.vtt), cleaned (tags, "[door slams]"/"(laughs)", "JOHN:" labels) and
translated; no speech model is loaded. Not used, and the audio transcribed as before, when the subtitles can't be
read, have under 30 lines or under 2 a minute (forced/partial), end before half the video, or don't read as English.
Measured on S06E01 and S06E03, against the human Swedish beside them: chrF 76.2 → 78.5 and 76.6 → 79.4; human words
shown at their time 70.7 → 73.0% and 66.5 → 71.2%. Also fixed: a two-speaker line ("- Where? - Here.") is wrapped with
each turn on its own line (the dash of the second turn used to end up at the end of the first line), in the plugin and
the engine.

## Run 54 — slow stream starts, pause while playing, a new film given up on (2026-12-22)

Slow stream starts (user report): the Jellyfin server's 1 Gbps link was full (117 MB/s in) and the file server's TV
disk ~50% busy (queue ~9). Most of it was Jellyfin's own library work (a scan since 11:28 refreshing every item:
embedded-subtitle extraction, up to ~20 whole-file reads at once and 91 MB/s, chapter images, probing), plus Asubz's
audio reads and the downloader. The user turned on "Wait while someone is watching". Checked it: it was only looked at
before each item, so an audio read already under way kept the network during a stream start, and a player that
vanished without reporting a stop would have held the work up until Jellyfin dropped the session. Now: while a
background item's audio is read, the gate is checked every few seconds; when someone starts watching, ffmpeg is
stopped (YieldException) and the item redone once nobody is (task and new-item processing; "Generate now" doesn't
yield). A player that hasn't reported in for 10 minutes no longer counts. A cancelled run left a 109 MB .wav in
Jellyfin's temp folder: ffmpeg was killed but not waited for, so the file was still open when it was deleted; now it
is waited for (up to 10 s). "The Cat in the Hat" was offered 5 minutes after it arrived, before Jellyfin had read its
streams, and failed with "no audio stream": that is now ItemNotReadyException, never a failure; new-item processing
tries again every 2 minutes (up to 10 times), the scheduled task skips it for that run. Tests: an endless named-pipe
source read by real ffmpeg stops within seconds of "watching" and leaves a deletable file; same after a cancel.

## Run 55 — the cleanup made Jellyfin refresh the whole TV library; temp files held a moment (2026-12-22)

At 15:43:42 the cleanup deleted 180 nonsense English subtitles (and their translations) in Naruto, Naruto Shippuden and
One Piece; at 15:46:42 Jellyfin's watcher refreshed those three series and the whole `\\192.168.1.8\TV` library. Asubz
reports every delete to ILibraryMonitor, but Jellyfin only ignores a reported path for 45 s after "complete"
(LibraryMonitor.ReportFileSystemChangeComplete), and the share's change notifications came about two minutes later
(server LibraryMonitorDelay is 60 s; refresh at +3:00). The events were in sibling folders, so the watcher rebased its
refresher onto their parent (CreateRefresher "They are siblings"), the library root. Fix: QuietPaths.Done reports
"complete" 3 minutes late for every write and delete, and the cleanup queues a refresh of each video it removed
subtitles from itself, so nothing is missed. Not observed live yet: it shows on the next cleanup or large batch.

A pause test failed once in five full runs: after ffmpeg had exited, its .wav still couldn't be deleted for a moment
(most likely a virus scan of the newly closed file). Production did the same one-try delete, so such a file was left
behind, and the delete right after reading the audio would have failed the whole item. Now SubtitleGenerator.TryDelete
retries for up to 3 s everywhere a temp audio or subtitle file is removed; leftovers are still swept at the next run.

## Run 56 — the English-subtitle read steps aside for streams too (2026-12-22)

Review of runs 53–55. The step-aside retry in the scheduled task is right (`n--`, then the gate at the top of the loop
waits and the same item is redone). Gap: since run 53 a video that only lacks translations can be translated from its
own English subtitles, and pulling an embedded track out with ffmpeg reads the whole file over the share, like the
audio read, but it neither stepped aside for a stream nor waited for a killed ffmpeg before deleting its file. Now
EnglishText.Reader checks every 5 s (YieldCheck) and throws YieldException like AudioExtractor, and waits for ffmpeg's
exit on a cancel or timeout. Test: real ffmpeg reading an endless .ass through a named pipe stops within seconds of
"watching". Server: idle since the task was cancelled at 16:28 (nothing new in asubz.log).

## Run 57 — release 0.5.19.0; nothing ran because the separate engine was switched on (2026-12-22)

Server: at 18:41 a new film was "left for the scheduled task, engine unreachable". The settings saved at 16:35:23 (when
the user turned on pause while playing) have UseRemoteEngine=true with http://127.0.0.1:8765, but nothing listens on
8765 there and until 16:28 the built-in engine did the work. The page's load and save are symmetric and a save before
the load finishes would clear the box, not tick it, so most likely a slip; the setting is the user's to change back.
The settings page only showed it as a banner on the overview tab; plain Save now pops up "Saved, but the engine does
not answer" with what to do. Released 0.5.19.0 with runs 52–57.

## Run 58 — a not-ready new video no longer holds up the queue (2026-12-22)

Checked, no change: the allowed-hours window (past midnight, start = end); the vanished-player rule against Jellyfin's
SessionManager (LastPlaybackCheckIn is UTC and set on every report; Jellyfin itself stops a session silent for >5 min,
checked every 5 min, so 10 min matches); the 2026-12-21 "Stream map '' matches no streams" failures (fixed in run 21).
Found: new-item processing is one item at a time, and run 54's retry of a video Jellyfin hasn't read yet waited in
place, 2 min × up to 10, holding up every new video behind it for up to 20 minutes. Now it goes back to the end of the
queue (AutoProcessor.Requeue, not before 2 minutes, once only if a library event queued it meanwhile) and the others
go first. Server: unchanged (0.5.18.0, separate engine ticked with none running; asked the user).

## Run 59 — the subtitle reader dropped number-only dialogue; a damaged timing line threw (2026-12-22)

Run 53's Srt.Read (used to translate from a video's own English subtitles) removed every trailing all-digits line of
a block as "the next block's number", so a last line of dialogue that is only a number ("What year was it?" / "1984")
was lost. Now a trailing number is removed only after a blank line, or when it is the number the next block should
have. An hour field of 11 digits made int.Parse throw OverflowException outside the reader's error handling, which
would have counted the video as failed; the timing pattern now takes at most 3 digits of hours (the line is then
not a timing line). The speaker-label rule (uppercase words and a colon at the start of a line) was read and left.
Server: unchanged (0.5.18.0; separate engine ticked with none running, nothing made since 16:28; asked the user).

## Run 60 — never translate from a commentary or title-only forced track (2026-12-22)

EnglishText.Pick skipped tracks flagged forced, but many releases say "forced", "Signs & Songs" or "Commentary" only in
the track title or file name. A commentary track runs the whole film and passes every Unusable check, so the Swedish
and Spanish would have been translations of the commentary; a title-only forced track that is the default was picked
first, rejected as too short, and the video was transcribed although a full English track was there. Now such tracks
(whole words forced/signs/songs/commentary/karaoke/lyrics in the title, or in an external file's name after the
video's own name, so "Signs (2002).en.srt" still counts) are never chosen. Sample of 200 .mkv on the file server:
Love.is.Blind.Sweden.S03E05 has a subrip "English (forced)" without the flag; A.Working.Man has one as PGS.
Server: unchanged (0.5.18.0; separate engine ticked with none running; asked the user).

## Run 61 — release 0.5.20.0 (2026-12-22)

Released runs 58–60: a not-ready new video goes to the end of the queue, the subtitle reader keeps number-only
dialogue and survives a damaged timing line, and commentary/signs/title-only forced tracks are never translated from.
Server: still 0.5.18.0 with the separate engine ticked and none running (nothing made since 16:28; asked the user).

## Run 62 — a new video was dropped while the engine was down (2026-12-23)

Server: nothing logged since "Killing Castro" (18:41) was "left for the scheduled task, engine unreachable", and the
Asubz task never ran overnight: it ships with no triggers ("manual until the user opts in") and the server has none.
So a new video arriving while the engine is down (here: the separate engine ticked, none running) was never done unless
the user started the task by hand. Now AutoProcessor.EngineDown puts it back in the queue every 10 minutes for 6 hours
(EngineAttempts 36), for an unreachable engine and for EngineUnavailableException from processing alike; one warning
at the start and one if it gives up. The settings text and the burst message now say the task runs only when started
or given a schedule.

## Run 63 — orphan cleanup and subtitle-file languages (2026-12-23)

Checked, no change: CleanOrphans while the share is unreachable (IsGone needs the video's folder or its parent to
exist and be non-empty, so an unreachable share deletes nothing). Hardened: SubtitleNaming.FromFileName took the first
language word of a subtitle name that doesn't start with the video's, so "English.Teacher.S01E01.swe.srt" read as
English and "...fr.srt" too. Now it walks back from the end over flags (hi, sdh, cc, forced, default, full) to the tag;
an unknown short code there (fr, pt-BR) means another language. All 6,384 external subtitle files on the file server
read the same under the old and new rule (no regressions, no current case). Server: unchanged (0.5.18.0; separate
engine ticked with none running; asked the user).

## Run 64 — the GPU engine left uploads behind after a restart (2026-12-23)

Review of engine/asubz_engine/server.py. Each job's upload (a film's audio) is removed when the job ends, but the job
list lives in memory: an engine stopped or crashed with jobs waiting left their uploads in ASUBZ_WORKDIR/asubz-jobs
for good, and nothing else ever removed them. Now sweep_leftovers() runs when the server module loads and removes
upload-named files (32 hex characters) older than an hour, so a second engine sharing the folder keeps its jobs.
Checked, no change: the pipeline's own files are in a TemporaryDirectory; the plugin treats "no such job" (404 after an
engine restart) as EngineUnavailable, not as the video's failure. Server: unchanged (0.5.18.0; separate engine ticked
with none running; asked the user).

## Run 65 — release 0.5.21.0 (2026-12-23)

Released runs 62–64: a new video is kept and retried while the engine is down, subtitle file names are read by their
language tag, and the GPU engine removes uploads left by a stop or crash. Server: still 0.5.18.0 with the separate
engine ticked and none running (asked the user).

## Run 66 — two new films seemingly ignored (2026-12-23)

Server: only one new video ("Killing Castro") logged by Asubz in a day, while the file server got "Ray Gunn (2026)"
(18:30) and "A Deadly Affair - The Pamela Smart Story (2026)" (18:31) too. Not a stuck queue: both ship with English,
Swedish and Spanish subtitle tracks (ffprobe: 41 and 35 subtitle tracks), so Missing() was empty and AutoProcessor
skipped them without a word. ("Process new item" lines in Jellyfin's log are its library scan visiting every film,
not additions.) Now that skip is logged at INF. Server otherwise unchanged (0.5.18.0; separate engine ticked with none
running; asked the user).

## Run 67 — a title-only forced track counted as having the language (2026-12-23)

The reverse of run 60: Missing() skipped flagged forced tracks, but a "Swedish (Forced)" or "Signs & Songs" track
flagged only in its title counted as having Swedish, so the video never got Swedish dialogue subtitles. Now
EnglishText.NotDialogue (title, or an external name after the video's) applies here too. Sample of 400 .mkv on the
file server: none affected today (all their Swedish/Spanish tracks are real or flagged). Server unchanged (0.5.18.0;
separate engine ticked with none running; asked the user).

## Run 68 — "Generate now" said "Started" with the engine down (2026-12-23)

The settings page's Generate now called AutoProcessor.GenerateNow, which checked only the item and answered 202; the
engine health check ran afterwards in the background and, with a separate engine that doesn't answer (the server's
state since 22 Dec 16:35), dropped the item with a log warning while the page said "Started: the subtitles appear in
a few minutes". Now the endpoint awaits GenerateNowAsync: the item checks first, then the engine, and the page shows
"Not started: the separate engine at … does not answer (start it, or untick …)". Server unchanged (0.5.18.0;
separate engine ticked with none running; asked the user).

## Run 69 — release 0.5.22.0 (2026-12-23)

Released runs 66–68: a new video that already has every language is logged, a Swedish/Spanish track forced only by
its title no longer counts as having the language, and Generate now checks the separate engine before saying
"Started". Server: still 0.5.18.0 with the separate engine ticked and none running (asked the user).

## Run 70 — skips that only hold for the built-in engine (2026-12-23)

Review of FailureStore. No expiry for failures, but on the server all 135 skipped videos are skipped for lasting
reasons (none from stalls or the share), so that is left. Found: 75 are skipped because "the built-in engine only
transcribes English" (dan 27, nor 22, swe 13, jpn 8, fra 2, rus 2, one untagged) and 60 because an earlier English
subtitle "read like another language" (Parakeet on Japanese/Swedish audio). Those reasons don't hold for the GPU
engine, which the server's settings point at, yet ShouldSkip ignored the engine, so those 135 videos would never be
offered to it. Now ShouldSkip(path, remoteEngine) passes over BuiltInOnly reasons when the separate engine is in use
(task candidates and ProcessAsync); the record is kept, so on the built-in engine they stay skipped, and a real failure
on the GPU engine replaces the reason. Server unchanged (0.5.18.0; separate engine ticked with none running).

## Run 71 — Swedish audio was translated to English and back (2026-12-23)

Following run 70 (non-English videos now go to the GPU engine): pipeline.process ran Whisper with task="translate"
for any non-English audio and made every target by Opus-MT from that English, so a Swedish film's Swedish subtitle
was Swedish → English → Swedish, losing meaning twice (13 of the server's 135 are Swedish). Now audio whose language is
one of the targets is also transcribed in that language and used directly; the other targets are still translated
from the English. MODELS sends Swedish to KBLab/kb-whisper-large, which no job had ever loaded (the translate path
forces large-v3), so load() now falls back to large-v3 when a per-language model can't be loaded. Not run on a GPU
here: tests stub Whisper. The settings page's Failures list no longer shows built-in-only skips as skipped while the
separate engine is selected. Server unchanged (0.5.18.0; separate engine ticked with none running).

## Run 72 — the GPU-engine path, and one dialogue separation per film (2026-12-23)

Plugin side of the GPU engine (RemoteAsync) read: it asks for exactly the missing languages and writes what comes back;
no change. Run 71 made a Swedish film two transcribe_robust passes (to English, then in Swedish), and each ran Demucs
over the whole film again, against a 120-minute job limit. Now transcribe_robust takes a shared `stems` dict and the
second pass reuses the dialogue stem. Tests stub Demucs and Whisper (no GPU here). Server unchanged (0.5.18.0;
separate engine ticked with none running).

## Run 73 — engine-side failures counted against the video (2026-12-23)

The user confirmed the separate engine setting is on purpose (testing). EngineClient.WaitAsync turned every "failed" or
"cancelled" job into InvalidOperationException, recorded as the video's failure (3 → skipped for good). A job the
engine fails for its own reasons (CUDA out of memory, a model it can't download, a full disk, a missing GPU library)
or that someone else cancelled (engine restarted or stopped) now throws EngineUnavailableException: the run stops and
the video's record stays clean. Errors from the audio itself (ffmpeg, decoding) still count.

## Run 74 — whole-plugin pass (2026-12-23)

The user asked for bugs anywhere in the plugin, not only the engine. Found: GeneratedStore.Check caught only
IOException when hashing a subtitle, so an unreadable one (UnauthorizedAccessException) escaped, and since the
scheduled task's candidate list calls Missing() inside a LINQ Where, one such file stopped the whole run before it
began. Now it counts as the user's (Edited), and the task leaves out, with a warning, any video whose subtitles can't
be checked. The overview's "skipped" count now matches the engine-aware rule of run 70. Read, no change: the
controller's endpoints, ItemRefresher.WithVersions, StreamPicker's commentary/audio-description handling.

## Run 75 — deep dive, file by file (2026-12-23)

The user asked for no releases until told, and a deep dive over everything. Read this pass: StoreFile/PathCompare,
AsubzLog, PluginFolders/Plugin, ModelStore (download, resume, hash, disk check), ModelCache, LocalTranscriber
(regions, hole filling, chunk partition), Wav/Flac readers, CueBuilder timing, CueTranslator, OpusMtTranslator, OpusMt.
Found: the clause retry for condensed translations (run 49) split at every comma, so "I owe him 10,000 dollars, and
…" was re-translated as "I owe him 10" + "000 dollars" and could come back as "10, 000". It now splits only at a
comma followed by a space, in the plugin and in engine/asubz_engine/translate.py alike. No other defect found in those
files. The old 0.5.14.0 folder on the server is marked Deleted; Jellyfin removes it at the next service start.

## Run 76 — deep dive, second half (2026-12-23)

Read: AutoProcessor (queue, settle and size checks, requeues, Generate now; one video at a time is kept by
SubtitleGenerator's gate), ProcessAsync, AudioExtractor and StreamPicker, EnglishText.Pick, the settings page script.
Checked with ffmpeg here: the surround filters on 2.1, quad, 3.0 and 4.0 audio (no centre channel) run without
error, and the missing centre reads as silence, which Wav.ReadDialogue16k already answers with the front-pair mix.
Everything the page shows from disk goes through esc(). Fixed: in "Generate now" search, an older, slower search
answer could replace the results of what was typed since; answers are now matched to the latest search. No release
(the user's standing instruction).

## Run 77 — translations that read too fast (2026-12-23)

asubz.log on the server: no new errors since 22 Dec; the Night Manager "Output file does not contain any stream"
failures (21 Dec) were the external-subtitle index shift fixed in run 21 (ffprobe: audio is file stream 1, Jellyfin
listed 2 because of the .sv.hi.srt beside it). Measured the server's latest output (Walking Dead: Dead City S03E01/06/08
sv+es, The Wolf and the Lamb sv): no cue over two lines, 2-8 lines over 42 characters, no line left in English, but
41-72 cues per episode read faster than 20 characters a second: a translation is longer than the English whose timing
it keeps. CueTranslator.ReadingTime (and _reading_time in the engine) now lets such a cue stay up into the pause after
it, up to MaxCps, never past the next cue less Gap or MaxDur, never shorter. Simulated on those files it fixes 2-16
per episode; most fast cues run straight into the next one, which only shorter wording or moving words between cues
could help.

## Run 78 — fast translated lines, second step (2026-12-23)

Simulated on the same eight server files (357 cues over 20 characters a second): sharing a multi-cue sentence's
translation by screen time as well as by the English lengths (a reading-speed term in CueTranslator.Balanced) removed
only 1-2, since the fast cues are mostly a whole sentence in one cue, said quickly; not done. An earlier start, at
most 0.3 s before the English timing and never into the previous cue, applied after run 77's longer end: 295 → 242
(0.5 s: 220, but such a line runs well ahead of the speech, which already has a 0.2 s lead). Added to
CueTranslator.ReadingTime and _reading_time in the engine alike.

## Run 79 — the remaining files (2026-12-23)

Read: ParakeetTdt (greedy TDT decoding, states kept only on a token, durations as frame steps: as onnx-asr),
SileroVad (batched windows with carried state and get_speech_timestamps: as faster-whisper), FailureStore, WorkGate,
LanguageCheck. No defect found. On the server, the 60 videos skipped because "an earlier English subtitle read like
another language" are all anime (35 Naruto Shippuden, 24 One Piece, 1 Naruto): true hits, not false alarms.
Nothing changed in code.

## Run 80 — translations too long for two lines (2026-12-23)

The 73 translated cues over 42 characters a line in the server's seven latest sv/es files were all one cue whose
translation could not fit two lines at all (85-110 characters on a 3-6 s cue): Wrap then gave two even lines of
43-55. CueTranslator.SplitLong (and _split_long in the engine) now shows such a cue, when it is on screen at least
2 s, as two cues one after the other, cut where both halves fit two lines, best after a punctuation mark and near
the middle, the time shared by length (each part at least MinDur). Replayed on those files: 73 → 0 over-long cues.
Runs before ReadingTime, so a part that reads too fast still gets the longer end and the earlier start.

## Run 81 — sound descriptions over two lines (2026-12-23)

The library's 1,389 English .srt files: all UTF-8 (no Windows-1252 to mis-read). But 225 of them hold 792 sound or
music descriptions spread over two lines ("(car door shuts," / "engine starts)", "[HAWAIIAN MUSIC PLAYING" / "OVER
SPEAKER]"). EnglishText.Clean removed descriptions line by line, so these kept both halves and were translated into
the sv/es files. Tags and descriptions are now removed over the whole cue before it is split into lines. Replayed on
all 1,020,946 cues: cues with a bracket left after cleaning 878 → 76 (the rest: brackets never closed). The engine
doesn't read English subtitles, so nothing changes there.

## Run 82 — old subtitles (2026-12-23)

The library's 1,170 Asubz sv/es files hold only 6 cues with brackets, so run 81's bug left little behind (most were
made from transcription). Two of those cues are runaway translations: an EU regulation for "As-salamu alaykum" (High
Value Target S01E02) and "50 pence (except for use in food manufacturing)" (MobLand S02E07). Both files were made on
21 Dec before 0.5.8.0 (09:22) added Tame, which today gives the English back for such a line. 625 Asubz files for
351 videos date from before 0.5.8.0 and lack every translation and timing fix since. Asked the user whether to add a
way to remake them (about a day of CPU on the server); nothing changed in code.

## Run 83 — checking and remaking Asubz's own subtitles (2026-12-23)

The user suggested a re-check of the files Asubz made. Measured first on the library's 1,198 Asubz files: content
signs (a word repeated 6+ times, over 40 characters a second) flagged 236 and 91 files, but most are real repetition
("Nej, nej, nej…", "Ha ha ha") or fast speech that today's version writes the same way, so remaking would change
nothing; not used. SubtitleCheck flags only what a remake improves: damaged files (no lines, a line ending before it
starts, out of order, overlapping; none found) and files written before 0.5.8.0 (625 for 351 videos, no guards against
invented translations). The settings page's Maintenance tab gets "Check made subtitles": Check (read only: counts by
reason and examples) and "Make them again", which starts the new task "Check and remake subtitles (Asubz)". It
removes only Asubz's own unchanged files, forgets them (so they don't count as deleted by the user), refreshes the
videos and queues "Generate subtitles (Asubz)", which keeps to the allowed hours and pauses for playback. Each
record now stores the version that wrote it, so a later fix can flag exactly the files it changes.
Found while measuring: Scrubs S02E07 has "No," about 30 times in 2.4 s where the show's subtitles have no line, from
Parakeet itself (the English was transcribed) and copied by the translations. The built-in transcriber now drops a
1-4 word phrase repeated more than 4 times in a row, as the engine's _derepeat does for Whisper.

## Run 84 — ideas from other subtitle plugins, 1: nightly run (2026-12-23)

The user asked to add all eight ideas from the survey of Jellyfin subtitle projects (WhisperSubs, subgen, go-subgen,
Subtitles on Demand, Subtitle Sync, subbuzz, Bazarr+, bazarr-jellyfin). First, as WhisperSubs: "Generate subtitles
(Asubz)" gets a default daily trigger at 02:00 (Jellyfin applies it only while the task has no schedule of its own),
so videos left to the task (a burst of additions, an engine outage) are done without anyone starting it; and the new
setting RunHourLimit (default 6, 0 = none) stops a run between two videos, leaving the rest for the next night.
"Check and remake" now starts the task only if it isn't running already.

## Run 85 — ideas 2: choose libraries (2026-12-23)

As Subtitles on Demand and Bazarr+ do: the Automation tab lists the movie and TV libraries with a tick each. The
setting stores the ones turned off (ExcludedLibraries), so a library added later is on. New videos and the nightly
task leave out a video only when every library it belongs to is off; "Generate now" works in any library.

## Run 86 — ideas 3: drop words with no voice under them (2026-12-23)

subgen's SPEECH_CHECK drops lines with no speech under them. Added as TranscribeOptions.SilentVad/SilentProb (a word
goes when the VAD's mean over it is under SilentVad and the model's confidence under SilentProb), and measured with
AccuracyBench (which can now save the VAD probabilities, ASUBZ_BENCH_VADDUMP=1, to tune such filters offline).
Today's code: fair recall 93.70%, precision 94.78%. Every threshold costs more real words than wrong ones: VAD 0.05 +
confidence 0.5 drops 8 of ~12,400 words (93.69% / 94.81%), VAD 0.1 + 0.9 drops 132 (92.96% / 94.99%), VAD 0.2 alone
561 (90.07% / 95.29%). The recogniser only hears what the VAD already took for speech, so there is little to catch:
shipped off (SilentVad = 0).

## Run 87 — ideas 4: next episode first (2026-12-23)

As subgen's QUEUE_NEXT_EPISODE: when an episode starts playing, AutoProcessor (now listening to ISessionManager.
PlaybackStart) queues the episode after it in the series (season, then episode number; specials have no "next"),
when it is a candidate in a ticked library, not skipped, and missing a language. It goes in without the 2-minute
settle wait; the work itself still waits at the gate, so with "pause while playing" on it starts once playback
stops. Setting QueueNextEpisode, on by default, on the Automation tab.

## Run 88 — ideas 5: a message when a video is done (2026-12-23)

As subgen's WEBHOOK_URL_COMPLETED: setting NotifyUrl (Automation tab, with "Send a test message"). When a video's
subtitles are written, or it fails, Notifier POSTs JSON in the background: "content" and "text" hold a sentence
("Asubz: subtitles ready for Scrubs S02E07 · My First Step (sv, es)"), so Discord and Slack webhooks show it as it is,
plus "event" (written/failed), "item", "path", "languages", "error". A failed or slow webhook (15 s) is only logged
and never holds up the work.

## Run 89 — ideas 6: check an English subtitle's timing before translating it (2026-12-23)

As Subtitles on Demand checks a downloaded subtitle against the audio. SubtitleSync takes six 2-minute stretches
spread over the video (away from titles and credits; ffmpeg seeks, so only those are read), runs the VAD on them,
and searches the shift (±20 s, 0.2 s then 0.02 s steps) and speed (same, or a 23.976/24/25 fps conversion, which must
fit 0.05 better) that best correlate "a subtitle is showing" with speech. Applied only when the fit gains ≥ 0.05, at
least 3 samples and 60% of them agree within 0.5 s, and the change is ≥ 0.3 s somewhere. Only the cues that are
translated are corrected; the English file is untouched. Setting CheckSubtitleTiming, on by default.

`SyncBench` on 10 random library videos with their English .srt, each as it is, shifted +2.5 s and -1.7 s, and
stretched as for 25 fps: all 10 as-is files kept (best shifts 0.0-0.4 s, gains ≤ 0.02), all 30 damaged copies
corrected back to within 0.1 s of the original. A first try required every sample to agree (spread ≤ 0.5 s) and
missed 4 videos where one stretch was music or silence; agreement is now the share of samples.

## Run 90 — ideas 7: continue where it stopped (measured, not built) (2026-12-23)

WhisperSubs keeps finished parts when its work is interrupted. In Asubz only the audio read (ffmpeg over the network)
and reading a subtitle track yield for playback; transcription and translation run at below-normal priority and never
yield. The server's log has no "someone started watching" stops in its last three files, and the read that would be
lost takes tens of seconds (South Park: extraction and transcription together 38 s). Resuming a killed ffmpeg would
mean stitching a WAV whose header was never finished, with a seek whose start must line up with a first_pts=0 resample:
a risk to every subtitle's timing for seconds saved. Not built; revisit if yields show up in the log.

## Run 91 — ideas 8: "make subtitles" from a video's own page (2026-12-23)

WhisperSubs (GeiserX/whisper-subs) adds a "Generate Subtitles" entry to the item page by writing a script tag into
Jellyfin's index.html (or through the File Transformation plugin), and queues the work with a 202. Changing Jellyfin's
web files is fragile (undone by every Jellyfin update, needs a writable web root), so Asubz uses Jellyfin's own
ISubtitleProvider instead: in a video's Edit subtitles → Search, for a language Asubz is set to make and the video is
missing, one result "Make Swedish subtitles with Asubz". Choosing it runs Generate now and then throws
SubtitleQueuedException: Jellyfin's DownloadRemoteSubtitles (read in its source) catches and logs that, writes no file,
and the page reports the download queued. Asubz writes, tags and records the file itself as always. Automated searches
(the "Download missing subtitles" task) get nothing, so enabling Asubz as a subtitle downloader queues nothing by
itself. The cost: one error line in Jellyfin's log per click, with a message saying it is not an error. Untested on the
server (needs the release).

## Run 92 — review of runs 84-91 before they reach the server (2026-12-23)

- Next episode first (run 87) ignored "Generate automatically" being off: someone who switched automatic work off
  still got episodes queued on every playback. Now it needs both settings (AutoProcessor.WantsNextEpisode), and the
  checkbox is greyed out without automatic work; the hint also says set hours apply.
- The webhook (run 88) never disposed its HTTP responses: each message held a connection until garbage collection.
- Checked and fine: a video Jellyfin hasn't read yet (ItemNotReadyException) is thrown before the failure-counting
  block, so it neither counts as a failure nor sends a "failed" message; the timing check needs 3 samples, so videos
  under 4 minutes are left as they are; the search provider gives nothing to Jellyfin's automatic subtitle task.

## Run 93 — "Make them again" could delete subtitles that were never remade (2026-12-23)

Check and remake (run 83) deleted a flagged file and left the rest to the Generate task, but that task skips a
language switched off, a library unticked, and a video on the skip list (3 failures, not English) or gone: those
files would have been deleted for good. Now only files the task would make again are removed
(SubtitleCheck.WouldBeRemade/Remakeable); the rest are kept and counted ("kept") on the page and in the log.
Also measured (accuracy, user report "wrong words, missing lines"): Parakeet run again on the mix, dynaudnorm or
other front mixes and merged by confidence: at most 93.70 → 93.97% recall, precision down; not worth twice the time.
Whisper large-v3 merged with today's Parakeet: 94.53% (+0.83), precision unchanged.

## Run 94 — accuracy deep dive: research, length reward, Cohere Transcribe 2 Nano (2026-12-23)

User report: "wrong words, missing lines"; slower on the CPU is fine. A research pass (four tracks: models, dialogue
separation, decoding, combination/correction; report kept outside the repo) ranked a stronger third model first,
found whole-episode music removal harmful on TV (65-episode test: WER 10.27 → 12.35% with htdemucs) and text-only LLM
correction neutral to harmful, and put the realistic ceiling against condensed official subtitles near 95.5-96.5%.

Measured on the nine clips (fair score; today's Parakeet: recall 93.70%, precision 94.78%):

| setting | recall | precision |
|---|---|---|
| greedy blank penalty 0.5 / 1 / 2 / 3 (length reward) | 93.97 / 94.02 / 94.19 / 94.13 | 94.46 / 93.89 / 92.61 / 91.09 |
| **Cohere Transcribe 2 Nano (450M), verbatim** | **95.09** | 94.05 |
| Cohere Nano, clean mode | 94.20 | 94.22 |
| Cohere Nano merged with Parakeet (best of 72 rules) | 95.13 | 94.07 |

The blank penalty buys found words with more wrong ones: not shipped (option BlankPenalty, default 0). Cohere Nano
beats Parakeet on every clip (Slow Horses 71.5 → 82.7, Rick and Morty 94.5 → 95.8, Family Guy 96.8 → 97.8), and a
merge with Parakeet adds nothing. Its extra words are mostly real speech the official subtitles leave out (song
lyrics, background announcements and shouting, bleeped swearing), so the lower precision is mostly not errors; song
lyrics written as dialogue need handling. CPU: 33-63 s per 12-minute clip at 6 threads in PyTorch fp32 (about 2.5
minutes per episode), 912 MB weights. Script: engine/bench/cohere_bench.py (transformers 5.27, CPU torch).
The built-in engine runs ONNX from C#: using it there needs an ONNX export (encoder, decoder with cache, the timing
heads) checked against these numbers.

## Run 95 — Cohere Transcribe 2 Nano in the built-in engine (2026-12-23)

Setting **Speech model** (Engine tab, `SpeechModel`: `parakeet`, the default, or `cohere`).

Export (engine/export): `cohere_export.py` wraps the encoder (log-mel → the decoder's cross-attention keys/values per
layer, a padding bias, and both word-timing heads) and re-implements a decoder step with an explicit self-attention
cache (RMSNorm, QK-norm, RoPE, grouped-query attention) on the model's own weights. Greedy tokens are identical to
transformers' `generate` on 5/5 test stretches, timing logits within 3e-3. The padding mask matters: without it the
timing heads were off by up to 189.

Quantization, on the 3 hardest clips (full precision: recall 89.89%): int8 decoder 89.86% (lossless), int8 encoder
MatMuls 89.44%, per-channel 89.08%; everything int8 on all nine clips: 85.56%. So the encoder stays full precision.

No converted model is hosted anywhere: `cohere_graphs.py` strips the graphs of every weight that equals a tensor of
Cohere's official bf16 model.safetensors (all but 1.4 MB of folded convolution weights), leaving 2.6 + 0.1 MB of graph
that ships inside the plugin with a recipe. On first use the plugin downloads the official files (pinned revision,
910 MB, SHA-256 checked) and rebuilds the full-precision weights from them (`CohereModel.Prepare`, 1.8 GB, each file's
SHA-256 checked against the recipe). The C# recogniser (`CohereAsr`): the plugin's own nemo128 features (mean
difference 0.001 from Cohere's extractor; measured on Slow Horses, 82.5% vs 81.4% with Cohere's own), greedy decoding,
and word times ported from the processor's `align_word_timestamps` (CTC forced alignment on the timestamp head, then
the boundary head's dynamic program; unit tests match the Python outputs exactly).

Measured on the nine clips (fair score; Parakeet: recall 93.70%, precision 94.78%):

| C# pipeline | recall | precision |
|---|---|---|
| VAD chunks as for Parakeet (≤30 s) | 94.38 | 94.67 |
| VAD threshold 0.05 / gap 3 s / both + padding 0.4 s | 94.42 / 94.36 / 94.61 | 94.28 / 94.50 / 94.37 |
| all of the audio, chunks 15-30 s | 94.87 | 93.69 |
| **all of the audio, chunks 17.5-35 s, no hole re-transcription** | **94.95** | 93.77 |
| same + drop unsure words where the VAD hears nothing | 94.92 | 93.91 |
| (Python, processor's 35 s chunks) | 95.09 | 94.05 |

The gap to Python was not the features or the int8 decoder but the VAD: in Slow Horses' chase the shouting over
music scores low and was never transcribed (Parakeet misses it too). Cohere stays quiet where there is no speech, so
it is given all of the audio (`CoverAll`, on for Cohere only): Slow Horses 74.4 → 80.5%. The words far from any
official line are mostly real speech the subtitles leave out (Landman's song lyrics, Slow Horses' station
announcements). Speed: 29-44 s per 12-minute clip at 6 threads (about 2.5 minutes per episode, ~1.7× Parakeet), peak
memory ~2.2 GB.

Bug avoided: the not-English check was calibrated on Parakeet and fails with Cohere. Its score stays at 0.20-1.13 on
Japanese (threshold 2.5) and its confidence is over the 0.80 floor on 3 of 6 Japanese clips (0.72-0.92). Cohere is
multilingual and writes Japanese speech in Japanese script even when asked for English, so a third sign was added:
the share of letters that are not Latin script (≥10% over 200+ letters). Japanese 27.8-85.3%, English 0.000. Swedish
is still caught by confidence (0.64-0.70; English 0.933-0.980).

Also: AutoProcessor's nullable warning (WantsNextEpisode now tells the compiler cfg isn't null when it returns true).

## Run 96 — review of the Cohere paths: model switch and damaged rebuilt weights (2026-12-23)

Two bugs in run 95's code, both fixed with tests:
- Switching the speech model measured free memory with the old model still loaded, so on a small server the switch
  to Cohere (2.6 GB needed) could be refused although Parakeet's ~1.3 GB was about to be released.
  `ModelCache.DropOther` now releases a replaced model before the measurement.
- A rebuilt weight file damaged at the right size failed every load, while the downloaded files checked out as intact
  ("its files are intact" every run). On a failed load the rebuilt files are now checked against their recipe's
  SHA-256 too, and damaged ones removed to be rebuilt from the download (`CohereModel.RemoveDamagedBuilt`).
Checked and fine: the model cache disposes the old model on a key change; cancellation stops between chunks
(at most ~35 s of work); an all-silent video gives no words rather than an error.

## Run 97 — Cohere disk handling (2026-12-23)

Three fixes in run 95's code, with tests:
- The disk was checked for the 1.8 GB of rebuilt weights only after the 910 MB download: a server with ~1.5 GB free
  downloaded for nothing and then failed every run. `SubtitleGenerator.CohereDiskShortfall` now checks download plus
  rebuild (what is still missing of each) before anything is fetched, with a message that suggests Parakeet.
- A build that failed part-way (disk full, cancelled, damaged download) left its temporary file, up to 1.5 GB, which
  then starved the next run's disk check. It is now deleted on any failure.
- The settings page counted only the download (910 MB, "ready" once downloaded); it now includes the rebuilt weights
  (modelMB, missingMB, modelReady).
The restructured build was re-run on the real files (decoder weights rebuilt, SHA-256 matched, model loaded and
transcribed).

## Run 98 — Cohere subtitle timing (2026-12-23)

The accuracy score compares words only, so timing was measured separately: each recognised word matched to the
official cue holding it (±3 s), counted inside when its midpoint is within the cue ±0.3 s. Parakeet: 96.4% of 11,625
matched words; Cohere (run 95's settings): 96.7% of 11,860, median word length 0.21 s vs 0.24 s, p95 0.58 vs 0.80 s.
So Cohere's timing is at least as good.

One defect: in Futurama "Yahoo!" lasted 14.6 s, which makes a 7-second subtitle (the cue limit) for a one-second shout.
Cohere's own Python processor gives the same (8.31-22.39 s on that chunk; 8.31-9.44 s when the chunk ends sooner):
its timestamp head keeps predicting the last word through the music to the chunk's end, which hearing all of the
audio makes more likely. Fix: `CohereAsr.CapLength`, at most 0.5 s + 0.2 s per letter (a digit counts three), within
1-3 s. 7 of 12,795 words shortened on the nine clips; the timing measure is unchanged otherwise.

## Run 99 — sweep: subtitle writer, timing check, next episode (2026-12-23)

- SRT writer with Cohere's text: its words add only $, *, % and : beyond Parakeet's punctuation (nine clips); nothing
  that breaks a cue or reads as a tag.
- SubtitleSync (run 89) reviewed: cancellation, slow seeks, temp files and short videos are handled. No change.
- Bug: the next episode was simply the next item in season/episode order. With two copies of an episode (1080p and
  4K files) playing the first queued the other copy of the same episode instead of the next one, and after a
  double-episode file (S02E01-E02) a stray E02 was "next". `AutoProcessor.Next` now takes the first episode after the
  current one's last episode number (IndexNumberEnd), with tests.

## Run 100 — webhook: work stopping is told; Discord-safe messages (2026-12-23)

The webhook (run 88) heard about single videos failing but not about what stops all work (engine or model
unavailable, disk full), the failure someone with a webhook most wants to hear. New event "stopped", sent by the
scheduled run and by automatic work when they stop for such a reason, at most once per reason per 6 hours
(automatic work meets the same outage with every new video). Messages now carry `allowed_mentions: {parse: []}`, so a
file named "@everyone" can't ping a Discord server, and are cut to fit Discord's 2000-character limit. Tests added.
Also reviewed the subtitle search provider (run 91): nothing to change.

## Run 101 — failed videos get one more attempt after an update (2026-12-24)

FailureStore reviewed: changed files are retried, an unreachable NAS keeps its records, a damaged store is kept as
.bad, path case follows the platform. Gap: after three failures a video was skipped until its file changed, even when
a new plugin version fixed the cause (0.5.5's audio-track fix needed a one-off migration to undo exactly that). Entries
now keep the version that recorded them and whether the skip is permanent (no English speech, nothing to transcribe:
any version decides those the same way). A non-permanent failure recorded by an older version gets one more attempt;
failing again records the new version, so it is tried once per version. Entries from before this change have no
version and stay as they are. Test added.

## Run 102 — invented and foreign languages: forced tracks and burned-in subtitles (2026-12-24)

Dune: Part Two transcribed with both speech models: in Chakobsa scenes both write English-sounding nonsense (mean word
confidence ~0.5 against ~0.95 for English), and the film is rightly not flagged "not English". The translations of those
lines exist only burned into the picture: not in the audio and not in the release's English .srt (checked: "We bless our
brother, Jamis", "If you drink you shall die" are absent from it), so Swedish/Spanish made from either source lacked
them. New: (1) BurnedIn: unsure stretches (runs of 2+ words, mean confidence < 0.6) are read at 2 frames/s from the
bottom 32 % of the picture with PaddleOCR (PP-OCRv3 mobile detector 2.4 MB + PP-OCRv5 English recogniser 7.8 MB,
ScreenText.cs); readings of one subtitle across frames are voted into one cue, lines under 0.9 confidence or off-centre
are dropped. When translating from the film's own English subtitles, the stretches are VAD speech with no cue.
(2) The release's forced English track is read and its lines added where the dialogue subtitles have none. The speech
model's guesses under those lines are left out of the English; the lines themselves go only into the translations
(they are on screen in English already). Setting "Read subtitles burned into the picture" (on). Dune: Part Two: 80
windows (339 s of video), 64 lines in 36 s, 197 nonsense words dropped. Mission: Impossible – The Final Reckoning
(false-positive check): 12 lines, all real burned-in translations of French dialogue (frames checked), one misread
("Ihe blink of an eye"). Bug found by a test: (1 - 0.32) printed as 0.6799999999999999 in the ffmpeg crop. Tests added.
Not yet run inside Jellyfin.

## Run 103 — review of run 102: Cohere reached under half the lines; untranslatable joins (2026-12-24)

(1) With Cohere as the speech model, unsure stretches reached only 28 of the 64 burned-in lines on Dune: Part Two:
Cohere often writes nothing for a language it doesn't know. Now clear speech (VAD 0.5) that got no word is read too
(BurnedIn.Wordless, LocalTranscriber.LastSpeech). Result: Cohere 148 lines, Parakeet 133 (was 64); none of them matches
an official English line nearby, so all are foreign-dialogue translations. (2) Burned-in lines mostly lack a final full
stop, and the translator joins cues into sentences until one ends: a line was translated together with what was said
next. Lines now get a full stop unless the next goes on in lower case. (3) Windows joined without a length limit held
all their frames in memory (a 10-minute stretch: ~600 MB); now read in pieces of 20 s. (4) Playback starting during the
reading was swallowed as an error and the subtitles made without the lines; it now pauses the job like the rest.

## Run 104 — Blu-ray image subtitles (PGS) as the English source (2026-12-24)

Several films here have English subtitles only as PGS images (Dune 2021's SDH track, Avatar: Fire and Ash "Full
Subs"); they were skipped as unreadable and the audio transcribed instead. New: Pgs.cs parses the .sup stream ffmpeg
copies out (compositions, palettes, run-length objects, fragments; resyncs on damage) into one grey picture per shown
subtitle with its exact start and end; ImageSubtitles reads each with ScreenText. EnglishText.Pick takes text tracks
first, then image tracks; PickForced likewise (forced PGS is common on Blu-rays). Dune (2021), English SDH PGS against
its own text track: 1703 pictures parsed in 0.8 s and read in 33 s; 99.4 % of the text track's words found; all 1285
lines start within 0.15 s. DVD VobSub (dvd_subtitle) is still not read. Without ONNX Runtime for the platform the
image track is passed over (transcribed instead). Tests: a hand-built PGS stream, damage, a missing end, track choice.

## Run 105 — foreign films with English burned in; intro and credits markers (2026-12-24)

(1) A video whose speech isn't English (audio tagged so, or the language check after transcribing) was skipped. Now it
is probed for English subtitles burned in: 40 frames from 8 to 88 %; 15 % of them with a centred line of 2+ words that
reads as English (share of the commonest English words, ~0.3 in English, a few % in Swedish/Spanish) means the whole
video is read (20 s pieces, 2 frames/s) and used as the English source. Measured: Train to Busan and Your Heart Will Be
Broken (Korean, Russian): 0 of 40, ~8 s each. A Train to Busan clip with 54 English lines burned in (on screen 31 % of
the time): 9 of 40, then 53 of 54 lines read at their time, 19 s for 5 minutes. (The clip's own subtitles were burned
1.984 s late, its video stream starting there; the reader's times match the stream's timestamps.) Looked for before any
model download (a test caught 220 MB of translation models being fetched first). Videos skipped as not English by a
version before 0.6.0.0 get one look. (2) Jellyfin's media segments (this server: 14,576 intros, 20,193 credits): words
in intro/outro stretches are left out (markers that would take over half the words are ignored), burned-in windows
and hardsub lines there are not read. Settings "Leave out intros and credits" (on).

## Run 106 — character names from the cast (2026-12-24)

Jellyfin's people carry each actor's role ("Paul Atreides", "Chani", "Feyd-Rautha"). Role words of 4+ letters that
are not common words (a 32,333-word list from the Opus-MT vocabulary, 94 KB embedded) are the names; a heard word
within 1 letter (2 for 7+ letters) of a name is changed when it isn't a common word, or is one heard with under 0.6
confidence; two words are joined when together they spell a name; plurals ("Harkonnens") stay. Dune: Part Two,
official-subtitle words matched: Parakeet 4,450 -> 4,461, Cohere 5,199 -> 5,210 (Ejamis/Ijamis -> Jamis, Stogar ->
Stilgar, Raban -> Rabban, Shani -> Chani...); no wrong changes in the 14/15 made. Names the model hears as several
common words ("still girl" for Stilgar) stay. Keeping names untranslated (item 8) was measured first: Opus-MT en-sv
copies Will, Grace, Hunter, Faith, Jamis, Stilgar as they are, so no stand-in swap was added. Setting "Correct
character names" (on).

## Run 107 — two-model vote and a second pass: measured, not built (2026-12-24)

(1) Parakeet + Cohere word vote ("best quality"). TV (run 94, 9 clips): best of 72 merge rules 95.13% against Cohere
alone 95.09%. Dune: Part Two, official words found: Parakeet 77.11%, Cohere 90.10%; Cohere with Parakeet's words put
in where Cohere has none, 90.24-90.38% while adding 78-388 words, most of them not in the subtitles. Twice the time
for +0.1-0.3%: not built. (2) Second pass on speech that gave nothing. Parakeet heard nothing on 220 official lines of
Dune (603 words; Cohere 76 lines, 168 words). Those lines decoded on their own: 314 of the 603 words back (VAD 0.05:
339), an upper bound, since the lines were picked from the official subtitles. The real version, the VAD's speech of
1 s+ with no words (89 stretches, 197 s) decoded on its own: 1 official word gained, 302 others added (confidence 0.5:
127; 0.7: 46 and none gained). The missed lines are where the VAD hears no speech, which Cohere's whole-audio mode
already covers; holes inside chunks are already decoded again (run 52). Not built. Bench: SecondPassBench.

## Run 108 — song lyrics marked ♪ (2026-12-24)

Official subtitles mark sung lines with ♪ (Family Guy 39 of 335 lines, Rick and Morty 17 of 218); Cohere writes the
lyrics as dialogue. Phrases of the nine accuracy clips (915 of 3+ words, 24 sung): timing alone (seconds per letter,
sung median 0.08-0.09 against 0.055-0.06) catches 10-20 spoken phrases per sung one at any threshold; the VAD's mean
speech probability is the better signal (sung median 0.12, spoken 0.83), and with words drawn out and no "!" (shouts
over gunfire score low too): VAD < 0.2, >= 0.07 s per letter, 3+ words: 16 sung phrases (11 marked ♪ in the official
subtitles, 4 lines of a country song in Landman they leave out, one more Rick and Morty lyric) against 6 spoken
(Futurama 3, Slow Horses 3), about one per 18 minutes. Singing as clear as speech (Family Guy's numbers, VAD 0.8-0.9) is
not caught. Since a wrong mark only changes how a line looks, they're marked "♪ … ♪", not dropped. Translation (both
engines) takes the marks off, translates sung lines apart from spoken ones, and puts them back; "♪ ♪" alone stays a
sound. Setting "Mark song lyrics" (on).

## Run 109 — shot changes; speaker dashes measured (2026-12-24)

(1) Shot changes. ffmpeg's scene score (0.3) on frames scaled to 160 px: 10 minutes of Dune: Part Two in 9 s (152
cuts), a 5-minute clip in 3.4 s, so about a second per minute of 1080p video. In those 10 minutes the official
subtitles end on a cut 16 times in 68 cues and start on one only 3 times; Asubz's cues ended on a cut 3 times in 66.
Ends now move back to a cut less than 0.5 s before them or are held on to one less than 0.6 s after them (0.3: 7, 1.0:
22), never under 1 s and never into the next cue: 16 of 66. Moving starts too put 14 on cuts, against the official 3
(they start with the speech), so starts stay. Only transcribed cues (a video's own subtitle tracks are timed already);
failures leave the speech timing. Setting "Time subtitles to shot changes" (on). (2) Speaker dashes ("- The jinn? -
Jinn."): 3-5% of official cues. A voice-pitch jump between two sentences sharing an official cue, 147 pairs on six
clips (46 with a change of speaker): 4 semitones catches 32 of 46 changes but also 37 of 101 same-speaker pairs; no
threshold is usable. Dashes need a speaker model: not built.

## Run 110 — correcting the English .srt itself (2026-12-24)

Run 89's timing check corrects only the copy that is translated. New setting "Correct the English .srt file too" (off:
Asubz doesn't change files it didn't make): when the check corrects an external English .srt, only the times of its
"-->" lines are rewritten, byte for byte otherwise (read as Latin-1, so a non-UTF-8 file, its tags and its line ends
stay as they were), through a temporary file; the file as it was before is kept as name.srt.asubz-original (not a
subtitle extension, so Jellyfin doesn't list it). An I/O failure is logged and the translations are still timed right.

## Run 111 — transcription quality per video (2026-12-24)

Which of the model's own numbers follow real accuracy (share of official-subtitle words found), nine clips × Parakeet
and Cohere: mean word confidence correlates 0.75, the share of words under 0.6 confidence -0.78, under 0.9 -0.73.
The share under 0.6 is kept per video (quality.json, 2,000 newest) with the source (transcribed, the video's own
subtitles, burned-in), model, words and lines read from the picture, and listed on the Maintenance tab least sure
first: "good" under 4 % (Landman 2 %: 94-96 % found), "fair" under 8 %, "check" above (Slow Horses' chase 10-13 %:
69-80 %). API: GET Asubz/Quality.

## Run 112 — bug deep dive 1 of 3: this batch's features together (2026-12-24)

The built-in end-to-end test (real ffmpeg, Parakeet, both translations) passes with every new setting on. Found:
- Name fixing split "Jamis'" (as in "Jamis' water") as "Jami" + "s'", so a misheard "Ejamis'" would have become
  "Jamiss'". The possessive is now "'s" or a bare "'"; test added.
- A series' cast was taken whole: Jellyfin's people include crew "roles" ("Teleplay", "Screenplay": not common words,
  so they passed as names) and hundreds of guest roles over a long series. Now actors and guest stars only, the
  episode's own first, then 30 of the series', 60 at most.
- Burned-in reading and the new cut finder took the video as `-map 0:v:0`, which is the cover image in a file with
  embedded cover art (it comes first in many MKV/MP4 files): no burned-in lines, no cuts. Now `0:V:0`, ffmpeg's video
  streams that aren't attached pictures.
- Moving a cue end back to a cut could make a long line faster to read than CueBuilder allows (17 characters a
  second), and holding it to a later cut could pass the 7 s longest cue. Both are now limits (Dune: 16 → 14 ends on cuts).
- Cut finding decodes every frame: only 16 of 152 cuts in 10 minutes of Dune were keyframes, so keyframe-only decoding
  doesn't work. 1080p HEVC measured at 2.8 s per minute; 4K would take some 20 minutes per film. Videos over 1080p
  keep the speech timing (logged).
- The .srt timing fix wrote two files into the media folder without telling Jellyfin's file watcher (the subtitle
  writer does, run 55); now reported like the writer's, and a failed write leaves no temporary file.
- VobSub (DVD image subtitles), the rest of item 1: 178 videos here have them, none without English text or Blu-ray
  subtitles too, so not built.

## Run 113 — bug deep dive 2 of 3: the whole flow, foreign films with English subtitles (2026-12-24)

Bug (since the built-in engine began skipping non-English audio): a film whose speech isn't English was skipped
even when it has English subtitles, though translating them needs no speech at all; the English track was only
offered for English audio. The test server's database: 550 videos with non-English audio and English subtitles, 403
of them without Swedish. Now the English track is offered whatever the audio; a non-English video is skipped only when
there are no usable English subtitles to translate and no English burned into the picture (looked for only then).
Their old "not English" skips are retried once by 0.6.0.0 (run 105's rule). New end-to-end test: Korean audio with an
English .srt gives Swedish and Spanish with no speech model and no English file. Also checked: nothing else filters
by audio language (the queue leaves it to the generator); the subtitle checker only flags overlaps and order, which
shot-change timing never makes; long ffmpeg runs added this batch (cut finding, burned-in reading, speech for the
burned-in gaps) all stop for playback.

## Run 114 — bug deep dive 3 of 3: burned-in end to end, stopping ffmpeg (2026-12-24)

New end-to-end test of the burned-in path through the whole generator: 5 minutes with Korean audio and 54 English
lines burned in, real text reader and both translation models: English, Swedish and Spanish written in 43 s, the
quality list says "burned-in". Checked: a video whose size Jellyfin doesn't list is read at a fixed frame size (only
the aspect is off, the text is still read). Fixed: the cut finder, stopped for playback or a stall, disposed ffmpeg
while its stderr reader could still be reading; it now waits for ffmpeg to exit and observes the reader (test with a
real film: playback stops it with YieldException).

## Run 115 — a "not English" skip is lifted when subtitles are added (2026-12-24)

A video skipped as not English (no English subtitles to translate, none burned in) stayed skipped until the video
file itself changed, so English subtitles added later (Bazarr, a download) were never translated, now that run 113
translates foreign films from them. Such a skip now records the subtitle files beside the video (names and sizes,
Asubz's own left out), and only those Jellyfin lists: a change lifts the skip. A file Jellyfin hasn't noticed yet isn't
in the record, so the skip keeps lifting (one probe of the picture, ~10 s) until Jellyfin lists it, instead of being
recorded as part of the skip. Other permanent skips ("no speech found") are unaffected. Test added.

## Run 116 — the GPU engine translates a video's own English subtitles too (2026-12-24)

The built-in engine has translated a video's own English subtitles when only Swedish/Spanish were missing (people
write them, so a better source than any transcript); the GPU engine always got the audio and transcribed it. Now the
same reading, checks and timing correction (one shared OwnEnglishAsync) decide it for both, and the GPU engine gets the
subtitles as an .srt upload, which it only translates (no speech step; engine test with the speech stubbed out to
fail). An engine older than this fails such a job (it tries to read audio from the .srt); the plugin then sends the
audio as before and logs that the engine should be updated. Engine faults (GPU, memory) are still engine outages.
The engine's new SRT reader is line-based: a cue's text runs to the next time line less the cue number, so doubled
line ends (\r\r\n, every line followed by a blank one, which a blank-line split cut into empty cues) still read.
Tests: a fake engine gets one .srt upload and the translations are written; an "old" fake engine gets the .srt, fails,
then the audio.

## Run 117 — stronger translation models measured; seven more languages (2026-12-24)

Item 9, measured, not built: the big Opus-MT models (tc-big en-es, and the Nordic tc-big en-gmq for Swedish), as the
only ready ONNX exports (quantized, ~350 MB each, against ~110 MB), on four English episodes whose own Swedish and
Spanish subtitles are in the file (Scarpetta S01E03, Family Guy S02E14, Criminal Minds S01E05, American Dad S05E07),
translated from their English subtitles with the plugin's own code (MtBench) and scored with chrF against the human
translations: Swedish 64.5/73.5/64.1/71.7 now, 64.6/73.5/63.7/71.8 big; Spanish 68.3/70.6/67.6/67.5 now,
68.4/70.3/66.3/67.2 big. No gain (the quantized big models also drop words now and then: "Hey, Lando." → "Lando."),
so the small models stay.

Item 10, built: "More languages" on the settings page: Norwegian, Danish, Finnish, German, French, Dutch and Italian,
each translated from the English like Swedish and Spanish. Opus-MT ONNX exports by Xenova, pinned revisions and
SHA-256 like the two in use (~110 MB each, downloaded only when picked); Norwegian has no small model, so it uses the
Nordic tc-big export with the target token >>nob<< (the translator can now put a target token in front). One table
(Local/Languages) gives the codes, names and the Jellyfin codes and words that count as each language ("nor", "nob",
"ger", "deu", "fre", "dut" ...), so an existing German subtitle is seen as German. A two-letter title word in a
subtitle file name is no longer taken for a language unless it is in lower case ("Stephen.King.It.srt" is not
Italian). The GPU engine accepts the same codes (NLLB has them all); an engine older than this refuses a job with
them, which the plugin now reports as "update the engine" (an engine outage, retried) rather than failing the video.
Tests: the codes, file names, the wanted list, a pinned model per language, the settings page, and each downloaded
model translating "My house is very old." into its language (the Nordic model gives different text for >>nob<< and
>>dan<<; a token a model lacks is refused).

## Run 118 — sound tags measured; speaker dashes built (2026-12-24)

Item 12, measured, not built: an English track with sound tags needs a sound classifier. CED (Apache-2.0, AudioSet's
527 classes; ONNX by sherpa-onnx, features checked on its test sounds: cat, whistling, a cappella, smoke alarm) run on
Scarpetta S01E03 in 2 s windows (base 24 s, tiny 3 s for 49 min), against the 104 sound tags of its SDH subtitles:
music 22 of 34 found (and long stretches the SDH names once), but laughs 1 of 22, sighs 1 of 14, doors 0 of 5,
breathing 1 of 13: SDH mostly tags sounds made while people talk, which a classifier over the mix misses. A track
that is mostly "[music]" is not worth a setting.

Item 11, built: speaker dashes. The pitch test of run 109 was unusable; a speaker embedding is not. On 253 two-sentence
official cues of the nine bench clips (65 with a dash), the cosine of the two sentences' voices separated changes from
same-speaker pairs with AUC 0.85 (WeSpeaker ResNet34-LM; 3D-Speaker CAM++ 0.82; both averaged no better); below 0.075
it catches 46% of changes at 5% of same-speaker pairs. On Asubz's own cues of the clips (108 min of audio, 7 s): 398
cues hold two sentences, 67 got dashes; where the official text decides (leaving out Family Guy, whose official
subtitles never use dashes): 10 right, 4 wrong, the rest split into two official cues (the usual sign of a change).
Only cues with exactly one inner sentence end and at least 0.5 s of each voice; not lyrics, not text the cue builder
already dashed. Computed while the audio is in memory, applied after names and lyrics; a voice model that can't be
downloaded or run costs the dashes only. The C# Kaldi fbank matches the Python reference (embedding cosine > 0.999).
Setting "Dashes for two speakers" (on); the voice model is 26 MB from the sherpa-onnx release, pinned by SHA-256. The
GPU engine doesn't do this yet. Also: the "Time subtitles to shot changes" text said starts move to cuts; only ends do
(run 109).

## Run 119 — speech in other European languages in the built-in engine (2026-12-24)

Item 2, built. The built-in engine skipped audio tagged with another language unless the video had English subtitles
to translate (run 113) or burned in (run 105). NVIDIA Parakeet-TDT 0.6B v3 is the same model family as the English v2
(the ONNX export by istupakov has the same layout; the plugin's transcriber runs it unchanged, only its 8,192-token
multilingual vocabulary differs) and hears 25 European languages. Measured on 10 minutes of Love is Blind Sweden
S03E06 (emotional reality-TV speech): 19 s to transcribe; 77.9% of the official Swedish subtitles' words found, chrF
66.8 against them; translated to English with Opus-MT sv-en, chrF 58.5 against the official English (translating the
official Swedish gives 69.7, the bound for this translator). Now, when the audio is tagged (or the release name says,
also scene style "SWEDiSH", which the name check missed before) as Swedish, Danish, Finnish, German, French, Spanish,
Italian, Dutch, Polish, Russian, Ukrainian, Czech, Hungarian or Estonian, and there are no English subtitles to use or
burned in: transcribed with v3 (650 MB, downloaded the first time), translated to English with that language's Opus-MT
model (Xenova exports, pinned, ~105 MB), and the other subtitles translated from the English; a subtitle in the spoken
language itself is the transcript, not translated there and back. Character-name fixing (English words) and the
foreign-dialogue merging are left out for such speech; lyrics, dashes and shot changes apply. Setting "Transcribe other
European languages" (on). Audio in other languages (Japanese...) is still skipped, now saying the engine "doesn't
transcribe this language". This server's library: 25 videos with known non-English audio and no English subtitles
(13 Swedish, 10 Japanese, 2 Russian); it uses the GPU engine, which already handles them.

## Run 120 — bug pass over runs 116-119 (2026-12-24)

Found and fixed: (1) the new skip for a language the built-in engine doesn't transcribe ("doesn't transcribe this
language") wasn't recognised as a built-in-only reason, so switching to the GPU engine or adding subtitle files beside
the video wouldn't have lifted it; (2) a video skipped as "only transcribes English" while "Transcribe other European
languages" was off stayed skipped after turning it on; it now gets another look (a language still not transcribed is
then recorded with the new reason, which stays). The early skip names the right reason from the start. Checked and
fine: settings page script, the order of lyrics and dashes, dashes on translated dash cues, old engines refusing new
languages (an outage, retried), the Norwegian model's renamed files, and a Swedish clip end to end.

## Run 121 — Norwegian in Jellyfin's subtitle search (2026-12-24)

Jellyfin's "search for subtitles" asks for a language by its own codes; for Norwegian Bokmål those are "nb"/"nob",
while Asubz's Norwegian subtitle is "no" (the code Jellyfin's table gives Norwegian, so the written
Name.no.asubz.srt is read as Norwegian). The provider compared the two-letter code as it came, so it never offered to
make Norwegian. The requested codes now go through the same alias table as subtitle tags ("nb", "nob", "nor" → no;
also a request with only the three-letter code). Tests for the mapping.

## Run 122 — speaker dashes: abbreviations and translation (2026-12-24)

Checked that dashes put on by the voice model survive translation: the turn splitter translates each "- " turn on
its own and keeps the dashes (new test through the real splitter). Found and fixed: a full stop after a title or
initials ("Mr. Smith", "Dr. Kay", "the U.S. Army") counted as a sentence end, so a cue like "I met Mr. Smith." was
a two-sentence candidate and could get a dash in the middle of one speaker's line. Titles (English and the common
European ones) and dotted initials no longer end a sentence.

## Run 123 — upper-case language tags (2026-12-24)

Run 117 stopped a title word ("Stephen.King.It.srt") from reading as Italian by accepting two-letter codes for the new
languages only in lower case. That also rejected "Film.DE.srt" or "Film.NO.forced.srt" beside "Film.mkv", so Asubz
would have made a German or Norwegian subtitle the video already has. After the video's own name only tags follow, so
there any case counts; the lower-case rule now applies only when the subtitle's name differs from the video's.

## Run 124 — an older GPU engine and the new languages (2026-12-24)

Checked: dashes skip lyric cues (their text no longer starts with the words), the model label in the quality list is
display only, the alias table covers the usual stream tags and region suffixes. Found and fixed: with a GPU engine
older than 0.6 (it accepts only Swedish and Spanish), ticking any of the new languages made every job fail with HTTP
400, which counted as an engine outage, so each run stopped at its first video: no Swedish or Spanish either, and a
"stopped" notice every run. Now the refused languages are remembered for 6 hours per engine address, the job is sent
again with the rest, and until then the engine isn't asked for them (no job only for a refused language); a video
that needs nothing else waits. Test with a fake engine that refuses.

## Run 125 — English speech under another language's tag (2026-12-24)

The run 119 path trusted the audio's tag: an English film whose track is tagged "swe" (wrong tags, Swedish releases)
would be transcribed by Parakeet v3 and then treated as Swedish. The "Swedish" subtitle would have been the English
transcript and the English one Swedish→English output of English text. New check: the share of the commonest
English words (less those other languages use too). Measured on subtitles: English 0.36-0.44, Swedish and Spanish
0.000-0.011, Parakeet v3's Swedish transcript 0.002; threshold 0.15, at least 150 words. Over it, the transcript is
handled as English (name fixes and burned-in reading too) and the tagged language is translated from it, its model
fetched then. End to end: a 3-minute English clip tagged Swedish (Scarpetta) gives an English transcript and a real
Swedish translation (26 s); the Swedish clip still goes the Swedish way (28 s).

## Run 126 — memory with many subtitle languages (2026-12-24)

The speech model has one slot (a switch frees the old one first, and free memory is checked before loading). The
translation models each had their own slot and stayed loaded for 2 idle minutes, with no memory check. Measured
here: a loaded Opus-MT model takes about 450 MB (int8 files of 100 MB; ORT's arena and optimised graph), the
Norwegian tc-big model about 350 MB. With all nine languages ticked that is about 4 GB beside the speech model.
Turning ORT's memory arena off halves it but translates about 50% slower, so instead the first two translation models
stay loaded between videos and any further language's model is released right after use (reloading takes 0.5 s;
7 s for Norwegian).

## Run 127 — the subtitle check and refused languages; tag-only endings (2026-12-24)

CI on Linux: green for every commit since the release. Fixed: (1) the subtitle check (which removes damaged or old
Asubz files so they are made again) only removes a file the Generate task would make; it still counted a language a
GPU engine refused lately (run 124) as makeable, so such a file would have been removed and not made again until the
engine was updated. Both now use the same list (MakeableLanguages). (2) Run 123 accepted an upper-case tag after the
video's name; "It.Follows.No.srt" beside "It.mkv" starts with that name too and would have read as Norwegian. Upper
case now counts only when everything after the name is a tag or flag.

## Run 128 — the GPU engine's subtitle translation; the settings page (2026-12-24)

Checked: the engine translates uploaded English subtitles with the same guards as the plugin (dash turns on their
own, ♪ lines without the marks and marked again); the plugin uploads text already cleaned of <i> and {\an8}; engine
tests pass; the line wrapper puts two dashed turns on their own lines. Fixed on the settings page: the language tile
showed only en / sv / es, so subtitles in the newer languages never appeared there; it now lists every language that
has subtitles (English, Swedish, Spanish first). The model estimate now counts the voice model (speaker dashes) and
says when the 650 MB model for other languages is still to come (fetched only when a video needs it).

## Run 129 — translation paths and the Swedish clip with dashes (2026-12-24)

Checked: every translation model load passes the target token (Norwegian's >>nob<<); the steps that use word
confidence (silent-word filter: no voice and unsure; lyrics: voice detector and drawn-out words, no confidence) don't
penalise other languages; the Swedish clip run with speaker dashes on gives no false ♪ lines and one dashed exchange,
kept through the English and Spanish translations. No bug found. README: the GPU engine section now says it handles
every language and what an engine older than 0.6 does with the newer languages (run 124); known limits mention
English speech under another tag (run 125).

## Run 130 — videos that wait on a refused language (2026-12-24)

Checked: a new video that needs only languages a GPU engine refused (run 124) waits through the usual not-ready path:
requeued after the delay, at most NotReadyAttempts tries, no loop. On the retry it no longer counts as missing
anything and was logged as "already has subtitles in all chosen languages"; the log line now names the languages the
engine doesn't make and says to update it. Jellyfin's subtitle search doesn't offer a refused language (a request
would fail).

## Run 131 — the voice model's loading (2026-12-24)

The CA1416 warning CI shows for LowPriority (a Windows-only thread call) is a false alarm: the call is behind
OperatingSystem.IsWindows(); the helpers are now marked Windows-only, which silences it. Looking at every ONNX session
for the same reason found a real gap: the voice model (run 118) was the only model not loaded through Load, so on
Windows its ONNX threads ran at normal priority instead of below playback, and a damaged download was never removed:
it would have meant "no speaker dashes" on every video for good. It now loads through Load; a failure still costs only
the dashes. End to end on the Swedish clip with the voice model's header overwritten (size unchanged): the subtitles
are made and the damaged file is removed, so the next transcription downloads it again (22 s).

## Run 132 — the speech detector's priority (2026-12-24)

Following run 131 through the other ONNX users: the speech detector (Silero) has a single thread (no pool to lower),
so its priority is the caller's. Burned-in reading runs it on the low-priority worker; the English .srt timing check
(run 110) ran it on a thread-pool thread at normal priority, over 12 minutes of audio per video, during playback too.
It now runs on the low-priority worker. The text reader (burned-in and image subtitles), transcription and translation
all run there already. New test runs the timing check's sampling on a generated tone (no test ran it before).

## Run 133 — where the text reader is loaded (2026-12-24)

On Linux ONNX Runtime's pool threads take the priority of the thread that creates the session, so every model is made
inside LowPriority.Run. The on-screen text reader (burned-in and image subtitles, run 105) was made on a thread-pool
thread instead, so on Linux (most Jellyfin servers) its threads ran at normal priority for as long as it stayed
loaded. (On Windows CreateLowered lowers them either way.) It is now made on the low-priority worker; the other five
models already were. End to end: the Korean clip with English burned in is read and translated as before (44 s).

## Run 134 — places that only knew three languages (2026-12-24)

Searched the plugin and engine for spots written when only English, Swedish and Spanish existed. Notifications carry
language codes (no name table); the remaining sv/es checks are deliberate (what an old engine knows; the case rule in
file names). The GPU engine's own-language subtitle (speech in a wanted language is transcribed in it, not via
English) is generic, so a German film with German wanted gets German straight from the speech. Release names with
"GERMAN.DL" (German and English tracks, untagged): the German track is usually first and is transcribed as German;
if the English one is picked, run 125's check handles it as English. No bug found.

## Run 135 — the speech languages left out (2026-12-24)

Parakeet v3 hears 25 European languages; the built-in engine uses 14, those with an Opus-MT model into English that
Xenova exports. Checked Xenova's 76 Opus-MT exports for the other 11: Portuguese and Romanian are covered by
opus-mt-ROMANCE-en (one model for the Romance languages), Latvian and Lithuanian by opus-mt-bat-en; Greek, Croatian,
Bulgarian, Slovak, Slovenian and Maltese only by the catch-all opus-mt-mul-en (much weaker). Portuguese (Brazilian and
Portuguese films and series) is the one worth adding; it needs the Romance model measured on real Portuguese audio
first. Waiting on the user's OK for that download.

## Run 136 — downloads after an interruption; models left on disk (2026-12-24)

Checked (after the user asked what a new user downloads): an interrupted model download resumes with an HTTP Range
request; a server that ignores the range gets the file from the start; each file is checked against its pinned
SHA-256. Found: nothing ever removed a model folder, so models of settings turned off stayed on disk for good (about
2.7 GB after trying Cohere Transcribe 2 and switching back, 650 MB for the other-languages model, ~100 MB per
language unticked). Deleting them by itself would mean downloading again when a setting is turned back on, so the
Engine tab now shows the disk the models use and how much of it the saved settings don't use, with a "Remove unused
models" button (confirmed first). It takes the generator's lock, so a model being used or downloaded is never
removed, and touches only folders directly under the models folder. Models fetched only when a video needs them
(other languages) count as used while their setting is on.

## Run 137 — the speech model chooses itself (2026-12-24)

The user asked whether a much better model than Parakeet exists, then: skip Cohere's 2B model, do what is best. Of the
two decoding tweaks the research ranked next, the length reward was already measured in run 94 (each found word
cost a wrong one: recall 93.70 → 94.19, precision 94.78 → 92.61; not shipped), and name boosting during decoding adds
at most a few tenths over the cast-name fixing done afterwards (run 107). The measured gain left unused was Cohere
Transcribe 2 Nano itself: 95.0% of official-subtitle words against Parakeet's 93.7%, better on every clip, at ~1.7×
the time and ~2.2 GB peak memory. New default for SpeechModel: "auto", Cohere on a server with 8 GB of memory or more
(as the runtime sees it, so container limits count), Parakeet otherwise; with auto a video gets Parakeet when free
memory or disk is short at the time, instead of a stopped run. Explicit "parakeet"/"cohere" stay; existing installs
keep the value they saved. The quality list names the model actually used, the Engine tab says which one auto chose,
and "Remove unused models" keeps Parakeet as auto's fallback. End to end: the default on this 16 GB machine
transcribes the sample with Cohere (34 s); the Parakeet test, now pinned to Parakeet, still passes (20 s).

## Run 138 — older settings and the automatic speech model (2026-12-24)

Run 137 said existing installs keep their speech model, but SpeechModel first shipped in 0.6.0.0: settings saved by
0.5.x (or never saved) have no SpeechModel, so they would have taken the new "auto" default and switched to Cohere on
update (910 MB download, 1.8 GB more on disk, slower runs) without anyone choosing it. This server's own settings
file has 19 settings and no SpeechModel. Now at start-up a settings file without SpeechModel gets "parakeet" (saved,
noted in asubz.log); a fresh install has no settings file yet and gets Automatic.

## Run 139 — the settings migration against Jellyfin's own plugin base (2026-12-24)

Run 138's check relies on how Jellyfin's BasePlugin creates the settings file. New tests construct the plugin with
Jellyfin's real BasePlugin and an XML serializer that works like Jellyfin's: a fresh install (no file) gets
Automatic; a file from an older version (no SpeechModel) keeps Parakeet, its other values intact, and the choice is
saved; a file that names a model keeps it. CI on Linux: green for every commit since the release. No bug found.

## Run 140 — the automatic speech model no longer swaps models on every video (2026-12-24)

With "auto", the check for whether this video can have Cohere measured free memory while the previous video's
model was still loaded. With Cohere itself loaded (~2.2 GB), a server near the limit saw too little free memory, gave
the video Parakeet (unloading Cohere), and the next video, now with memory free, Cohere again: every video unloaded
one model and loaded the other. The same mistake run 96 fixed for the load check. Now the check counts the loaded
speech model as available (FreeForCohere): Cohere loaded means only the audio is new; Parakeet loaded adds its
~1.3 GB back. The pre-load check that follows was already right.

## Run 141 — the automatic speech model: status, recorded model and quality labels (2026-12-24)

Checked what "auto" touches beyond the choice itself. The Engine tab's counts leave out Parakeet as auto's fallback,
which is right: like the other-language model it is fetched only when a video needs it. The model recorded per video
is only displayed, and no code compares the setting with a model name. The quality labels (good under 4% unsure
words, fair under 8%) were set on Parakeet; with Cohere far more servers now get Cohere's confidences. From the saved
transcripts of the nine accuracy clips: Cohere marks 3.9% of words unsure (1.8-10.2% per clip), Parakeet 5.6%
(2.2-12.1%), in step with their misses (5.0% and 6.3% of official-subtitle words), so the labels mean the same with
either model. No bug found.

## Run 142 — a new install's first Cohere run (2026-12-24)

With "auto", Cohere is now what most new installs run first, so its first run was checked. The weights rebuild runs
at low priority, stops on cancel, and a cut-off build deletes its partial file (a 1.5 GB leftover would starve the
disk check). Timed from a folder holding only the three downloaded files: rebuild, load and a minute transcribed in
25 s together (this machine's SSD), so the progress bar's silence during the rebuild is seconds, perhaps a minute
on a slow disk. Files as expected (encoder.weights 1.52 GB, decoder.weights 369 MB). No bug found.

## Run 143 — speed deep dive: Cohere decodes four chunks at a time (2026-12-25)

The user asked for speed and performance without making anything worse. Measured first, per 12-minute clip at 6
threads (Landman): Parakeet 18.5 s (encoder 13.9, decoder 3.0 in 3,357 steps, VAD 1.1, features 0.5); Cohere 51 s
(encoder 22.0, decoder 24.6 in 2,368 steps of 10 ms, word timing 2.5, VAD 1.1). Translation into one language 6.5 s.

**Shipped: batched Cohere decoding.** The decoder reads its 369 MB of weights each step and is limited by memory
bandwidth, not arithmetic (2, 4 and 6 threads all ~25 s). The decoder graph was re-exported with a batch axis
(cohere_export.py; the weights recipe is byte-identical, same SHA-256, so installed weights stay valid and the 100 KB
graph is replaced on the next run), and CohereAsr.RecognizeBatch decodes chunks together: each encoded on its own,
shorter ones padded and masked by the padding bias, a chunk leaving the batch when it ends; the cache goes from step
to step in the runtime's buffers (copying it made ~20 MB of garbage per step). On the nine clips: the same 12,800
words with the same times as one at a time, recall/precision 94.97/93.77 unchanged, 7:12 → 5:15 (−27%). Batch 4:
peak memory ~+300 MB (Cohere's memory estimate 2.6 → 2.9 GB); batch 8 was only 7% faster for ~+800 MB. The decoder now
uses 2 threads (as fast as 4 or 6), leaving cores for transcoding. Parakeet's decoder passes its state on the same way
(no copy per token): byte-identical output, 18.5 → 17.9 s.

**Tried, not shipped:**
- Cohere int8 decoder (ONNX Runtime dynamic quantization, rebuilt from the official file with exact rounding): 25%
  faster but recall 94.88 / precision 93.58; keeping the output layer and embedding in full precision: 94.88 / 93.81,
  with Slow Horses (the hardest clip) losing 8 words. Not lossless; kept aside as a possible opt-in.
- Thread spinning (no gain), more decoder threads (no gain).
- Larger translation batches (16: 4.3 s, 32: 3.1 s against 6.5 s) change the translations a lot (16: 164 of 259
  cues differ), and so does the batch of 8 against one at a time: the int8 Opus-MT models quantize activations per
  batch, so a sentence's wording depends on its neighbours. Worth a quality bench (one sentence at a time against 8).

## Run 144 — review of run 143's batched decoding: a chunk with no audio (2026-12-25)

Re-running run 143's new test on the 13-second sample (it had passed on a Landman minute) cut two of its chunks past
the end of the audio, so they were empty, and found an edge case: in a batch, a chunk with no audio frames attends
only to padding and came out with another chunk's words; alone it gives nothing. The plugin never sends a chunk under
0.1 s (LocalTranscriber skips those), so subtitles were not affected, but RecognizeBatch now keeps such a chunk out
of the batch (empty result) and the test cuts its chunks within the audio plus an empty one. Also: the step's results
are taken over right after the decoder call (no leak if anything after it fails). CI green for run 143.

## Run 145 — translation batch size: 32 sentences at a time (2026-12-25)

Run 143 found translations depend on the batch (the int8 Opus-MT models quantize activations per batch), so this
measured whether that costs quality, through the plugin's own path (sentence splitting, guards, sorted batches):

| batch | FLORES-200 en→sv chrF++ / BLEU | en→es chrF++ / BLEU | time sv / es (1,012 sentences) |
|---|---|---|---|
| 1 | 65.12 / 42.51 | 52.44 / 26.01 | 374 / 467 s |
| 8 (was shipped) | 64.95 / 42.39 | 52.42 / 25.88 | 77 / 96 s |
| 32 | 64.95 / 42.26 | 52.43 / 25.92 | 30 / 36 s |

Paired bootstrap (1,000 resamples, chrF++): batch 1 better than 8 in 92.9% (sv) / 61.3% (es), not significant, at
5× the time; batch 32 against 8: 50.7% / 56.3%, a coin flip. On four episodes against their official subtitles
(document chrF++, mean): sv 66.31 → 66.35, es 65.89 → 65.92, each episode within ±0.2. Time per episode for both
languages ~35 → ~14 s. TranslateBatch is now 32. The GPU engine is unchanged.

## Run 146 — batches of 32 with the larger translation models (2026-12-25)

Run 145 measured the new batch of 32 on the standard models only. On Scarpetta (789 cues), one process per run:
standard en→sv 22.5 → 9.1 s, peak 599 → 644 MB; tc-big Nordic (Norwegian) 12.1 → 8.9 s, peak 649 → 788 MB;
tc-big en→es 13.1 → 9.7 s, 646 → 795 MB, chrF++ against the official Spanish 63.41 → 63.70. The larger models gain
less and hold ~140 MB more for the seconds translation runs; kept at 32. CI green for runs 143-145. No bug found.

## Run 147 — listing the library no longer reads every subtitle; audio extraction checked (2026-12-25)

Audio extraction was already lean (only the chosen track mapped, -vn -sn -dn, the default resampler, low priority).
But GeneratedStore.Check, which tells our unchanged files from ones someone edited, read and hashed the subtitle file
on every call, and the scheduled task calls it for every wanted language of every video (Missing), as does every
metadata refresh (HasStale). This server: 1,275 subtitles, all on a NAS share, read on each task run. Now the file's
size and modification time are recorded when its content is confirmed (on writing, or on the first full check of an
older entry); while they are unchanged, listing trusts them. Everything that deletes or replaces a file (RemoveStale,
RemoveForRemake, removing foreign-language files, orphan cleanup) still reads it in full (verify), so a user's edit is
never overwritten even if it kept the size and time. Tests: an edit that keeps size and time is trusted by listing
but caught before removal; an edit that changes them is seen; an old entry is read once, then trusted.

## Run 148 — subtitle stamps learned while listing are saved (2026-12-25)

Run 147 kept stamps confirmed during listing in memory until the next change to the store. On a library that is
already complete nothing changes it, so after every Jellyfin restart the first task run would read all files again,
and stamps of entries written by 0.6.1.0 would never be saved. The task now saves them once after listing
(GeneratedStore.SaveLearned, only when something was learned). Test: the stamp survives a new store on the same folder.

## Run 149 — notifications: no half emoji, refused messages logged; subtitle check reviewed (2026-12-25)

SubtitleCheck/CheckSubtitlesTask after run 147: listing trusts the stamp, but every removal still goes through
RemoveForRemake's full read, so an edited file is never removed (its "lines are out of order" test can't fire, since
Srt.Read sorts; harmless). Notifier: a message over 1,900 characters was cut at a fixed index, which could split an
emoji's surrogate pair and send invalid text; now the cut steps back one. A webhook answering with an error status
(Discord 400, a wrong address's 404) was silent, only connection failures were logged (at debug); now a warning with
the status. Test: an emoji straddling the cut stays whole. CI green for runs 147-148.

## Run 150 — another version's subtitles no longer undo a "not English" skip; work gate reviewed (2026-12-25)

FailureStore.Sidecars, which lets English subtitles added later lift a built-in-engine "not English" skip, counted
every subtitle named "<video name>*". Beside "Film (2020).mkv" that includes "Film (2020) - 4K.en.srt", the 4K
version's. The skip is recorded with only the files Jellyfin lists for the video but checked against all of them, so
the two never matched: the skip was lifted on every task run and the whole film's audio extracted and judged again,
forever (the same for any video whose name starts another's). Subtitles that start with a longer video name in the
same folder now belong to that video. Test: the skip holds run after run; the film's own English subtitle still
lifts it. WorkGate (allowed hours, pause while playing, silent players) reviewed: no fault.

## Run 151 — other name matching and folder listing reviewed (2026-12-25)

After run 150's mix-up of two versions' subtitles, the other places that match files to videos or list folders:
SubtitleNaming.FromFileName only reads files Jellyfin already assigned to the video (no ownership guess); the log's
Clear deletes only its own numbered rolled files; CleanTempFiles deletes only asubz-<guid>.wav/.flac older than 12 h
(a running job's file is far younger); QuietPaths and ItemRefresher (versions by Jellyfin's own links) are sound.
No bug found. CI green through run 150.

## Run 152 — "GERMAN.DL" and "MULTi" releases are not taken as single-language (2026-12-25)

StreamPicker reviewed: the track order (commentary and audio description last, then English, the default flag, the
most channels, the lowest index) and FileIndex (external files shift Jellyfin's numbering) are right. But for untagged
audio, ReleaseLanguage took "Film.2020.GERMAN.DL.1080p" as German. DL (dual language), MULTi and DUAL mean several
audio languages, usually with English, so the built-in engine skipped (or transcribed as German) a video with an
English track. Such names now say nothing about the language: the track is tried as English, and the speech check
after transcribing still rejects one that isn't. "WEB-DL" (a source, not dual language) still counts: Springfloden's
SWEDISH.WEB-DL stays Swedish. Tests: three multi-audio names give no language.

## Run 153 — ASS hard spaces in English source subtitles (2026-12-25)

EnglishText reviewed (Pick/PickForced order, NotDialogue, the usability checks): sound. Clean, which prepares an
existing English subtitle for translation, removed ASS line breaks (\N, \n) but not the hard space \h, and ffmpeg's
ASS→SRT conversion keeps it as two characters (checked: "Wait\hhere," comes out as is). Every such line reached the
translations with a made-up word. \h is now a space. Only the plugin cleans these texts, so the GPU engine's
translations are covered too. Test: the case as ffmpeg writes it. CI green through run 152.

## Run 154 — ASS vector drawings in English source subtitles (2026-12-25)

Following run 153: ASS drawings ("{\p1}m 0 0 l 100 0 100 100 0 100{\p0}", fansub signs and masks, often inside the
dialogue track) come out of ffmpeg's ASS→SRT as the bare commands (checked: the tags go, the numbers stay), so
EnglishText.Clean kept them and the translations got lines of numbers. Clean now removes a drawing: "m" and two
numbers, then further commands and numbers, not inside a word. Tests: a drawing alone, one inside a line, and text
with numbers that is not a drawing. Over the 37 SRT files in .bench the pattern matches nothing.

## Run 155 — GPU engine: "only English missing" no longer translates Swedish and Spanish for nothing (2026-12-25)

EngineClient reviewed. A 400 from the engine only ever means unknown languages, and a done job always holds every
target (and English, except for subtitle translation, which is never asked for English), so the 404 → "engine
restarted" mapping can't misfire. But when only English was missing (a video that has Swedish and Spanish from
elsewhere), the plugin sent targets="" and FastAPI takes an empty form field as missing: the engine's default "sv,es"
applied, and every such job spent GPU time on two translations nobody fetched (checked with FastAPI 0.168.3: "" →
"sv,es", "," → none after the engine's own split). The plugin now sends "," for no targets; works with the engine as
installed, no engine update needed. Also: the job-id response's JsonDocument is disposed. CI green through run 154.

## Run 156 — engine server reviewed; test for "," (2026-12-25)

engine/asubz_engine/server.py: one job at a time, uploads removed on every path (cancelled while queued, failed,
dropped mid-upload), constant-time key check, terminal jobs pruned after 24 h; cues.py's to_srt/from_srt drop empty
lines on both sides, so a block can't end early. No fault. New engine test: "," gives no targets, "sv,es" and an empty
field (FastAPI's default) give sv,es, so run 155's plugin fix is pinned on the engine side too. 26 engine tests pass
locally (pytest added to the local engine venv; CI already runs them). CI green for run 155.

## Run 157 — AutoProcessor and QualityStore reviewed (2026-12-25)

AutoProcessor: the failure list and one-at-a-time are enforced inside ProcessAsync (ShouldSkip first, then the
generator's semaphore), so "Generate now" running beside the queue waits its turn as documented; burst limit, settle
and size checks, engine-down and not-ready retries, and NextEpisode (copies and double episodes not "next") are
sound. OnItemUpdated's HasStale checks IsOurs (memory) before any file is looked at, and since run 147 only stats
the files. QualityStore: capped at 2,000 entries, oldest dropped. No bug found. CI green through run 156.

## Run 158 — timing correction no longer leaves some lines of the English file unshifted (2026-12-25)

SubtitleSync reviewed: the shift/speed search, the agreement and "worth it" checks are sound. But Retime, which
corrects the user's English .srt in place (the original kept as .asubz-original), matched only hh:mm:ss,mmm with
exactly two-digit minutes/seconds and three-digit milliseconds, while Srt.Read, which the timing was measured on,
accepts 1-2 and 1-3 digits ("0:0:1,5" = 1.5 s). Lines written that way kept their old times while the rest moved:
the file came out half shifted (the translations, made from the parsed cues, were right). Retime now takes the same
forms, reads "1,5" as 1.5 s like the reader, and writes the full form. Test: a file mixing short, dotted and full
times, read after Retime, equals the corrected cues. Shift and speed of all other tests unchanged.

## Run 159 — ShotChangeReader and BurnedIn reviewed; Retime takes a cue number on the time line (2026-12-25)

ShotChangeReader: ffmpeg's progress lines keep the stall watch fed, 0:V:0 skips cover art, and without -copyts the
cut times start at 0 like the extracted audio. BurnedIn: a 2-minute cap per window (killed, skipped), input seeking
keeps frame times right. No fault. Run 158's remaining gap: Srt.Read finds the times anywhere in a line
("4 00:00:07,000 --> 00:00:08,000"), Retime only at its start, so such a line kept its old time; it now takes any line
with "time --> time". Test extended with that line. CI green for run 158.

## Run 160 — an API key that can't be sent is reported, not a bare error (2026-12-25)

AsubzController reviewed: admin-only (RequiresElevation, tested), engine clients from Jellyfin's pooled
IHttpClientFactory. But EngineClient's constructor throws for an API key with a control character (a pasted tab),
and three callers didn't catch it: Engine/Health and "Generate now" gave the settings page a bare 500 instead of the
reason, and the automatic queue logged an error and dropped the new video instead of waiting for the engine as for
any other engine problem. Now: the health check and Generate now return the message; the queue treats it as the
engine being down (retried for 6 hours). The scheduled task already failed with the message on the dashboard.
Test: Engine/Health with a tab in the key answers ok=false with the reason.

## Run 161 — settings page: no library text reaches the page as HTML (2026-12-25)

config.html's script reviewed for injection: every name, path, error and reason from the library goes through esc()
or textContent; the only values inside attributes are Jellyfin item ids (GUIDs). No hole. esc() built its result
with a div's innerHTML, which escapes < > & but not quotes, so a future use inside an attribute would have been one;
it now escapes " and ' too. The script still parses (node --check); esc('a"b'c<d>&') gives
a&quot;b&#39;c&lt;d&gt;&amp;. CI green for run 160.

## Run 162 — model downloads and plugin folder tidying reviewed (2026-12-25)

ModelStore: every file verified against its pinned size and SHA-256 before use; a resume (HTTP Range) hashes the
part already on disk from its first byte, a server that ignores the range starts over, an overlong body stops before
filling the disk, free space is checked first, a stall times out and is retried. PluginFolders: only inside a
Jellyfin version folder, other platforms' runtimes removed only when this one's is present, older Asubz folders
removed DLL first (a loaded one is left whole). No fault; a misplaced doc comment (TryDelete's "first" sat on Status)
moved. CI green for run 161.

## Run 163 — English subtitles written in capitals are no longer taken for another language (2026-12-25)

Libraries reviewed (sound). LanguageCheck.TextScore, which EnglishText.Unusable uses to reject a video's English
subtitles that "don't read as English", is the share of capitalised words mid-sentence (gibberish spelled as English:
0.152 and up, threshold 0.13). Closed captions written all in capitals (US broadcast CC, older DVDs) scored ~1.0, so
real English was thrown away and the video transcribed instead of translated from the human text. Words all in
capitals no longer count, and a file mostly in capitals isn't judged this way (null: kept). On the 28 .bench SRTs
every score dropped slightly (shouted words gone), none changed verdict; the closest, fg.en, 0.119 → 0.112. Tests: 40
capitalised lines read as English; title-case gibberish still reads foreign. CI green through run 162.

## Run 164 — closed captions: times kept, ">>" speaker marks become dashes (2026-12-25)

After run 163 let English closed captions in capitals through, EnglishText.Clean on them: the speaker-label pattern
(capitals, then a colon) also matched a time, so "AT 10:30 WE LEAVE." was translated as "30 WE LEAVE."; a label's
colon may no longer be followed by a digit ("JOHN:", "- MAN 2:" still go, "9:15" stays). Broadcast captions mark a new
speaker with ">>" (">>>" a new subject), which was kept and translated as text; at the start of a line it is now a
dialogue dash. Tests for both.

## Run 165 — closed captions in capitals are translated from sentence case (2026-12-25)

Since run 163 English captions written in capitals are used as the translation source; the Opus-MT models were
trained on ordinary text. Four episodes' English subtitles, translated to Swedish as written, in capitals, and in
capitals put back into sentence case (lower case, capital after . ? ! and a dialogue dash, "I"/"I'm" restored; names
lose their capital), chrF++ against the official Swedish:

| episode | as written | capitals | sentence case |
|---|---|---|---|
| cm | 71.94 | 61.76 | 71.80 |
| scar | 70.38 | 60.42 | 68.99 |
| ad | 62.42 | 53.55 | 61.34 |
| fg | 62.22 | 54.05 | 61.56 |

EnglishText.Reader now puts a file that is mostly capitals (4× more capitals than small letters, 200+) into sentence
case after cleaning; both engines get their English source through it. A normal file with shouted lines is left as
it is. Tests: SentenceCase cases, MostlyCapitals on both kinds of file.

## Run 166 — release pipeline reviewed; the manifest push is retried (2026-12-25)

release.yml: tests, a compile check against Jellyfin 12.4, version only from a well-formed tag, zip published before
the manifest names it. update_manifest.py: version format checked, MD5 of the built zip, an existing entry replaced,
newest first; 5 script tests pass. Gap: the manifest commit was pushed to main once; a commit landing on main while
the release built (these loops push often) made the push fail, leaving the release on GitHub but never offered to
Jellyfin servers. Now rebased and retried up to 5 times (only manifest.json changes, so the rebase can't conflict).
Untested until the next tag: the workflow only runs on one.

## Run 167 — two speakers keep a line each in the translations (2026-12-25)

Half the .bench English subtitles write the dialogue dash attached ("-Who is it?" / "-It's me.": cm 163 lines, scar
117, fg 20; ad, Dune and lib write "- Who"). CueBuilder.Wrap gives each speaker a line only for a spaced dash, so
those turns were rewrapped by length, mostly with the dashes lost. EnglishText.Clean now writes a line-initial dash
apart (before a letter or quote; "-10 degrees" stays). And when one speaker's translated turn ran past 42 characters
the wrap fell back to a split mid-sentence ("- Är skyddsanordningen fortfarande / aktuell? - Runt klockan."); a
speaker's line may now run up to 8 over (SpeakerSlack; the engine's _wrap the same). Swedish, opus-sv:

| episode | cues with one speaker a line | a dash stranded mid-line | chrF++ |
|---|---|---|---|
| cm | 0 → 78 | 1 → 0 | 71.94 → 73.86 |
| scar | 11 → 58 | 1 → 1 (the model's own dash) | 70.38 → 70.20 |

Tests: Clean spaces an attached dash, not a minus; Wrap's slack in the plugin and the engine.

## Run 168 — lyrics marked with ♫ or # are translated as lyrics (2026-12-26)

Lyrics.IsMarked knew only a leading ♪, so lines from English subtitles that mark songs with ♫ or "#" were joined with
the spoken lines round them and sent to the translator marks and all (Strip already dropped "#", not ♫). Now ♪, ♫ and
"#" followed by a space ("#1 fan" is not a song) mark a lyric: translated on its own without the marks and marked ♪
again; Clean drops a line of only ♫ as it did ♪ and #. The engine's translate.py (_is_marked, _strip_notes) the same.
Tests: all four mark styles through CueTranslator with a recording translator; the engine's _is_marked. CI green for
runs 166-167.

## Run 169 — lines wholly in italics stay italic in the translations (2026-12-26)

EnglishText.Clean removes every tag, so narration, voices off screen and phone calls set in italics lost them in the
Swedish and Spanish. Of the six .bench English files only Dune: Part One's uses italics: 163 of 1,285 lines wholly,
23 partly. The reader now marks a line that is wholly italic (after the English check, so the tags can't sway it);
CueTranslator translates it as a unit of its own without the tags, and after merging and splitting sets each output
cue in italics whose middle falls in an italic English cue. Italics inside a line are still dropped. The GPU engine
gets the English without tags (an engine older than this would translate them as text). Dune to Swedish: 162 italic
English cues (one is empty after cleaning), 162 italic Swedish ones, no stray tags. Tests: the reader on an .srt file,
CueTranslator with a recording translator (no "<" reaches it).

## Run 170 — review of everything changed since v0.6.1.0 (2026-12-26)

Read the whole diff since the last release (26 files, +460/−128) for bugs the passes themselves brought in. Checked:
the italic marks reach only CueTranslator, the English .srt written for a missing English track (valid there) and the
time-only steps (SubtitleSync, BurnedIn); they are stripped before the GPU engine; lyrics inside italics keep both
marks; the speaker-label regex still sees "- JOHN:" after the attached dash is spaced; GeneratedStore trusts a stamp
only after a hash confirmed it; the release workflow's push loop survives `bash -e` (a failed push in `&&` does not
exit). A "Multi.French" release name looked missed, but a language word in ordinary case is never taken for a tag, so
there is nothing to skip. No change.

## Run 171 — English subtitle files in Windows-1252 (2026-12-26)

An external English .srt was read as UTF-8 whatever it was. Many older .srt files are Windows-1252: their curly
apostrophes ("don’t"), "…", dashes and accents all became "�" in the English handed to the translator. Srt.Decode now
goes by a byte-order mark (UTF-8, UTF-16 LE/BE), then strict UTF-8, then Windows-1252. An external .ass or .vtt goes
through ffmpeg, which refused a Windows-1252 one outright ("Invalid UTF-8 in decoded subtitles text", exit 69), so the
video's English subtitles were not used at all; it now gets "-sub_charenc CP1252" when the file isn't valid UTF-8.
Device paths ("\\.\pipe\…") are not read ahead: on Windows even a size query takes a named pipe's one connection
(found by the run-56 yield test, which feeds the reader through a pipe). The generated-file checks read only
Asubz's own UTF-8 files and are unchanged. Tests: Decode on all four encodings; a Windows-1252 .srt through the
reader; a Windows-1252 .vtt through the reader and ffmpeg. The GPU engine gets the English as UTF-8 from the plugin.

## Run 172 — overlapping lines are no longer "damaged"; small overlaps trimmed (2026-12-26)

"Check and remake subtitles" called a file damaged when two lines overlapped by more than 0.05 s. But translations
made from English subtitles keep the source's overlaps (often ~0.1 s), and a burned-in sign during the dialogue
overlaps by design (BurnedIn.WithBurned merges by start). A remake writes them the same, so every check removed the
file and made it again for nothing. Overlap is dropped from SubtitleCheck.Problem (no lines, a line ending before it
starts and out of order stay). CueTranslator.TrimOverlaps ends a line where the next begins when it runs up to 0.5 s
into it and the next starts 0.5 s or more later: the two lines no longer flicker on screen together; a longer
overlap (the sign) is kept. CheckSubtitlesTask also saves the file stamps its review confirmed (SaveLearned, as run
148 for the Generate task), so the next check doesn't hash every file again. Tests: overlaps through CueTranslator;
the check rule; the old test that asserted the overlap rule now asserts the opposite.

## Run 173 — the GPU engine trims small overlaps too (2026-12-26)

The engine's translate_cues now ends with _trim_overlaps, the port of run 172's CueTranslator.TrimOverlaps: a line
that runs up to 0.5 s into the next ends where the next begins, when the next starts 0.5 s or more later; a longer
overlap (a sign during the dialogue) is kept. Test: tests/test_engine_text.py, the same four cues as the plugin's test.
CI green for run 172.

## Run 174 — lines at the top of the picture stay at the top in the translations (2026-12-26)

"{\an8}" (and {\an7}/{\an9}) at the start of an SRT line puts it at the top, over a caption or on-screen text, as
.bench lib.en.srt does for 17 lines (a place caption, an interview under a name card); its official Swedish keeps
them (18). Clean drops every {…} tag, so Asubz's translations put them at the bottom, over that text. As for italics
(run 169), the reader marks a line that begins with a top tag; CueTranslator translates it without the tag, as a
unit of its own, and sets "{\an8}" again on each output cue whose middle falls in a top English cue (italics inside
it kept: "{\an8}<i>…</i>"). The GPU engine gets the English without tags (Placement.Plain). lib to Swedish: 17 top
English lines, 17 top Swedish ones, no stray braces. Tests: the reader (top, top + italic, {\an2} dropped);
CueTranslator with a recording translator (no "{" or "<" reaches it).

## Run 175 — the GPU engine keeps italics and top placement too (2026-12-26)

Runs 169 and 174 sent the GPU engine its English without <i> and {\an8}, since an engine that doesn't know them
would translate them as text. The engine's translate_cues now handles them as CueTranslator does: translated without
the tags, a unit of their own, tagged again on each output cue whose middle falls in a tagged English cue. Its
/v1/health answer lists "features": ["styles"]. The plugin asks before uploading the English .srt
(EngineClient.HasFeatureAsync) and keeps the tags only for an engine that lists the feature; an older engine, or one
that can't be asked, gets them stripped as before. Tests: engine translate_cues with a recording translator (no tag
reaches it; top + italic, italic alone), the health answer; plugin HasFeature on four health answers.

## Run 176 — fixing the timing of a UTF-16 English .srt (2026-12-26)

SubtitleSync.Retime edits an English .srt byte for byte through Latin-1, which keeps UTF-8 and Windows-1252 files
as they are. A UTF-16 file has a zero byte between letters, so no time line matched: the "fix" changed nothing, the
file kept its wrong timing and nothing was logged (FixEnglishFile returns quietly when the bytes are the same), while
the translations were timed right. Retime now reads a file with a UTF-16 byte-order mark (little or big endian) as
UTF-16 and writes it back the same, mark included. Tests: both byte orders shifted by a second, mark and text kept;
both fail on the old code.

## Run 177 — a sentence carried over after "..." is translated as one (2026-12-26)

CueTranslator.Units ended a unit at any end mark, "..." and "…" included, so "Is it all you see today..." /
"...violence in movies" went to the translator as two halves. Continues() now keeps them one unit when a line ends
in dots and the next starts with dots or in lower case (still at most 4 cues, no gap over 1.5 s). About 70 of the
4,400 .bench English lines (fg 28, scar 17). chrF++ against the official Swedish moves within noise (fg 62.70 → 62.82,
scar 70.20 → 70.25, ad 62.42 → 62.37; removing the dots at the join: 62.81 / 70.39 / 62.14), but the changed lines read
better: "de goda, gammaldags värderingarna" where the halves lost "goda", "slå bronsåldern i röven vilken dag som
helst" for a cut-off idiom, "Jag väntade mig inte att se er båda här" for a truncated line. Dots kept as written. The
engine's _units the same (_continues). Tests: Units in the plugin, _units in the engine.

## Run 178 — two flaky tests (CI failed on run 177's commit) (2026-12-26)

CI failed on 1cb85f7, not on its change: ControllerTests.Reports_unreachable_engine saw the built-in engine
("ok = True, builtIn = True"). SettingsMigrationTests makes a new Plugin, which replaces Plugin.Instance with default
settings, and wasn't in the "Plugin.Instance" collection, so under full parallelism it could run during the
controller tests (pre-existing; run 160's test added one more exposed). Now in the collection, as is
OtherLanguageEndToEndTests (it sets the plugin too; needs models, so it never ran in CI). Also flaky here:
SubtitleReadYieldTests created its named pipe inside the server task, so under load ffmpeg sometimes looked before it
existed and the read ended at once with no yield; the pipe is made before the read starts. Here, full-parallel runs
failed 2 of 6 before and 0 of 12 after. Note for later passes: run the suite once without MaxParallelThreads=2 too, as CI does.

## Run 179 — a short common word is never taken for a character name (2026-12-26)

Names.Fix changes a common word heard with under 0.6 confidence when it is a letter or two from a cast name. Run 106
measured it on Dune: Part Two's cast, which has no short names. With the first film's cast added (Leto, Liet, Yueh,
Piter, Harah...), the same transcripts got "let's" -> "Leto's" (Parakeet once, Cohere twice) and "lies?" -> "Liet?".
A common word of 4 letters or fewer is now never changed; longer ones as before. Every right fix stays (they are all
from words that aren't common: Ejamis, Raban, Stogar, Garney, Channi, chai...). Official-subtitle words matched, wider
cast: Parakeet 4,460 -> 4,461, Cohere 5,208 -> 5,209; the film's own cast unchanged (4,461; 5,209, the same as before
this change). Test: "Let's" and "lies?" kept with Leto and Liet in the cast, "Raban," still fixed. Full suite also run
at full parallelism, as CI does: 501 pass.

## Run 180 — cue end timing against a film's official subtitles: measured, no change (2026-12-26)

Open since run 35 (which measured starts): cue ends on a real film. Dune: Part Two, transcript words through
CueBuilder.Build, each cue paired with the official line it overlaps most (at least half its length):

| | pairs | start, ours − official (p10 / median / p90) | end, ours − official | ours: end after last word | official: end after our last word |
|---|---|---|---|---|---|
| Parakeet | 707 of 963 | −0.43 / −0.19 / +0.32 | −0.28 / +0.29 / +0.94 | +0.08 / +0.12 / +0.72 | −0.81 / −0.06 / +0.88 |
| Cohere | 872 of 1,144 | −0.37 / −0.12 / +0.08 | −0.58 / −0.06 / +0.38 | +0.12 / +0.12 / +0.44 | −0.14 / +0.23 / +0.80 |

With Cohere's words our ends are within 0.06 s of the official ones (median); the official lines hold about 0.1 s
longer after the last word (0.23 against our 0.12). Parakeet's later ends come from line breaks, not the tail: the
official line often ends before our last word, which belongs to their next line. A longer tail is a style choice,
as the lead-in was (run 35): not changed without the user.

## Run 181 — the plugin's and the engine's translators agree line for line; "-♪" spaced (2026-12-26)

Runs 167-177 changed CueTranslator and its port in engine/translate.py side by side. Checked together: six .bench
English files (Dune's italics, lib's {\an8} lines, fg, scar, cm, ad) read by the plugin's reader, then translated by
both with the same stand-in model (upper case) inside each side's guards (OpusMtTranslator.Guarded; the engine's
guarded()). Without the plugin's guards scar differed on 26 lines (the engine keeps "Um..." as it is; so does the
plugin's guard), and one difference was real: "-♪ The nights are mine..." / "- Dorothy." kept its attached dash,
since run 167's AttachedDash looked only for a letter or quote after it, so the plugin's wrap put both speakers on
one line. ♪, ♫ and # now count. After that, all 4,277 cues identical in text and timing. Test: Clean spaces "-♪".

## Run 182 — README brought up to date with runs 169-175 (2026-12-26)

The README's "Subtitles from elsewhere" item now says that italic and top-placed lines stay so in the translations
(the GPU engine from its version with the "styles" feature on) and which file encodings are read. The settings page
and DESIGN.md describe nothing these runs changed. Character names: the README's wording still holds after run 179.

## Run 183 — translator fuzzing; output kept in start order (2026-12-26)

5,000 random cue lists, with the marks the reader sets (whole-line italics, {\an8}, ♪ and #, dashes, "...", empty
and very long lines, overlapping times), through CueTranslator with a stand-in model. Checked: no crash, no line
ending before it starts, start order, no tag left inside a line, two lines at most. One real failure: a long line
split in two (SplitLong) beside a line overlapping it (a sign during the dialogue, both from 12.8 s) left its second
half after the next line, so the file was out of order, and the check task's "out of order" rule would remove and
remake it on every run (as overlaps did before run 172). The output is now sorted by start before the timing steps,
in the plugin and in the engine's translate_cues. The fuzz is kept as a test (2,000 lists, TranslatorFuzzTests),
with the case found as its own test in both; all three fail on the old code.

## Run 184 — transcript chain fuzzing: no fault found (2026-12-26)

As run 183 did for the translator, the whole chain after the speech model: 8,000 random word streams (up to 60
words, pauses up to 4 s, words up to 3 s long, a fifth of zero length, overlapping times, repeated starts, a quarter
shuffled) through CueBuilder.Build, Lyrics.Mark, ShotChanges.Snap (random cuts), BurnedIn.WithBurned (random signs)
and CueTranslator with OpusMtTranslator's guards. At every stage: no crash, every line ending after it starts, start
order, no negative time, no empty line, two lines at most. Nothing found; kept as TranscriptChainFuzzTests (1,500).

## Run 185 — text cleanup gives the same result when run again (2026-12-26)

Property tests: EnglishText.Clean on 20,000 random strings (speaker labels, ">>", attached dashes, ASS and HTML tags,
\N and \h, drawings, notes, brackets, capitals) should give what a second cleaning keeps; Srt.Write then Srt.Read
on 5,000 random files should give the same lines (it does, to the 0.5 ms the format holds). Clean failed the first
on 85: the line-start steps ran in a fixed order and one could uncover another's mark. "JOHN: -Who?" lost its label
after the dash step had run, so "-Who?" stayed attached; "JOHN: >> Hi" kept its ">>" caption mark. The three
steps (">>", label, attached dash) now repeat until none changes, at most three times. Kept as
CleanAndSrtPropertyTests (5,000 strings, 2,000 files) and LineStartStepsTests (the four orders).

## Run 186 — Asubz's own subtitle names always read back as their language: checked, no fault (2026-12-26)

SubtitleNaming.FromFileName decides which languages a video already has from external file names, with guards
against title words ("It", "No", "Film.DE", "English.Teacher", runs 63/117/123/127). Property: every name PathFor
writes reads back as its language, for 16 awkward video names, 11 language codes (no and nb included), tagged
(.asubz) or not, beside the video or in the metadata folder: 704 cases, all right. Kept as OwnNamesReadBackTests.

## Run 187 — the two translators agree on random input too: checked, no fault (2026-12-26)

Run 181 compared CueTranslator and engine/translate.py on six real files. Now 1,500 random cue lists (italics,
{\an8}, ♪ and #, dashes, "..." carried over, lower-case continuations, abbreviations, quotes, long lines, overlapping
times), written by Srt.Write and read the way the engine reads them, each translated by both with their guards and an
upper-case stand-in model: all 1,500 identical in line count, text and timing (to 2 ms). Not kept as a test: it needs
both the plugin and the engine's Python.

## Run 188 — typed-in settings: reviewed, no fault (2026-12-26)

Engine URL: a path without a trailing slash keeps its last part (the base gets one), an address without http(s)
is refused with an example (shown on the page and in the queue since run 160), a key with a trailing space or newline
still works, one with control characters is refused with a message. Numbers: CpuThreads 0 or less means automatic
and is capped at the core count; the allowed hours are clamped to 0-23, a window past midnight works, equal hours mean
all day; MaxItemsPerRun and RunHourLimit 0 mean no limit; the log size has a 1 MB floor and backups 0-20; the job
timeout has a 5-minute floor. No change.

## Run 189 — state files survive an interrupted save (2026-12-26)

StoreFile (generated.json, failures, quality) wrote a .tmp and moved it over the file, but without flushing it to
disk first: after a power cut some file systems leave the moved file empty. A damaged generated.json then meant
starting over, and Asubz took its own subtitles for the user's: never replaced when the video is upgraded, never
checked. Now the .tmp is flushed to disk before the move, the file it replaces is kept as .bak, and a damaged or empty
file loads the .bak (still copied to .bad for inspection). Tests: a broken and an empty generated.json fall back to
the previous save; without a .bak it starts over as before. The first two fail on the old code.

## Run 190 — subtitle files flushed to disk before they are renamed into place (2026-12-27)

WriteSubtitleAsync wrote name.srt.tmp and renamed it, without flushing it first. After a power cut a file left
empty would no longer match its recorded hash, so GeneratedStore would call it edited by the user and it would never
be made again. The .tmp is now flushed to disk before the rename, as StoreFile does since run 189. Leftover .tmp files
were already removed when an item finishes, whatever the outcome. Covered by the existing write tests (FixesTests,
LibraryMonitorTests).

## Run 191 — "Make again" for a movie, episode, season or whole show (2026-12-27)

Asked for by the user: remaking one title's subtitles meant deleting the files by hand, then "Allow regenerating
deleted subtitles" (for the whole library), then "Generate now" per episode. Now the Generate now tab also finds shows
and seasons, and every result has "Make again" (POST Asubz/Remake/{id}): it checks the engine first (nothing is deleted
while it can't make them again), removes Asubz's own unchanged subtitles of each video in the languages it makes now
(edited files, other people's subtitles and languages unticked since are kept), clears the deleted mark for those
videos, and queues them as Generate now does, in season/episode order. Found while writing the tests: the first draft
would have deleted subtitles of an unticked language and never made them again. Tests: what is removed and kept; an
engine that doesn't answer removes nothing.

## Run 192 — a deleted subtitle that Jellyfin still lists no longer counts as present (2026-12-27)

Missing() takes the languages a video has from Jellyfin's stored listing. "Make again" (run 191) and the check task's
remake delete our file, forget it, queue a refresh and then ask what is missing, usually before the refresh has run:
the deleted file was still listed, no longer ours, so it counted as present and nothing was made again (Make again
would report "nothing to make" after deleting the files). A subtitle the user deleted since the last scan had the
same effect. Now a listed external file that is gone (PathCompare.IsGone: a share that is down proves nothing) doesn't
count. Test: a listed, deleted Film.sv.srt counts as missing, and as present once it exists; fails on the old code.
An older test listed files it never created and now creates them.

## Run 193 — Make again only for a movie, episode, season or show (2026-12-27)

POST Asubz/Remake/{id} took any item: a library folder's or a collection's id would have removed and remade every
subtitle Asubz made in it in one call. The page only offers those four kinds, and now the server refuses the rest
with a message. Test: a folder is refused.

## Run 194 — fewer file lookups when listing the library (2026-12-27)

Run 192 looked up every listed external subtitle on disk, for every video, on every listing: on a share with
thousands of videos that is thousands of extra lookups per run. Now only languages Asubz would make are looked up,
tracks inside the video count first (no lookup), and a language stops being looked up once one file of it is found.
Same results; all tests pass.

## Run 195 — Jellyfin's subtitle search offers a language whose Asubz subtitle was deleted (2026-12-27)

A subtitle of ours the user deleted is remembered so automatic runs don't make it again. The search dialog on a video
page ("Make … subtitles with Asubz") used the same rule, so asking for that language by hand offered nothing. Now the
search counts a deleted one as missing, the offer's id carries the language ("<item>-<lang>"; a bare id still works),
and choosing it lifts the deletion mark for that video (all its versions) and language only. Missing gained
deletedCounts, ForgetDeleted a language filter. Tests: deleted counts as present for automatic runs and missing when
asked for, the mark lifts for one language only, the id carries the language. (The new test can't build against the
old code: the parameters are new.) Also: PauseWhilePlayingTests' pipe was made inside its task and ffmpeg sometimes
looked for it first (Windows only, about 1 run in 4 at full parallelism); it is now made before, as in run 178.

## Run 196 — Asubz's log: rotation reviewed; extra backups removed after lowering the limit (2026-12-27)

One lock covers rolling and writing, a failed roll (file open in a viewer) still writes the line, and logging never
throws into the work. Gap: lowering "log backups" (say 5 to 2) left asubz.log.3-.5 on disk forever. The roll now
deletes numbered backups past the limit. Test: five old backups, limit 2, one roll leaves .1 and .2.

## Run 197 — the webhook test sends the address in the body, not the URL (2026-12-27)

Asubz's log never contains the webhook address (refusals log only the status code). But "Send test" on the settings
page put it in the query string, and Jellyfin logs a slow request's full URL: a Discord webhook's token would end up
in Jellyfin's log, and a webhook test is often slow. The page now sends {"Url": ...} in the body; the query form still
works. Test: the body's address is the one checked. Not tried in a running Jellyfin.

## Run 198 — who can call Asubz's API: reviewed, no fault (2026-12-27)

AsubzController is admin-only (RequiresElevation) and no action opts out. The video page's "Make … with Asubz" goes
through Jellyfin's own subtitle endpoints, which need the user's subtitle-management permission. Nothing guarded the
admin rule, so a test now fails if the policy changes or any action gets AllowAnonymous or another policy.

## Run 199 — Make again on a show: the first episode now, the rest when nobody is watching (2026-12-27)

Make again handed every video to the "Generate now" runner, which ignores playback and the allowed hours (right for
one video asked for by hand). For a whole show that meant hours of full CPU while people watched. Now the first video
starts right away and the rest go through the automatic queue, which waits for the work gate (nobody watching, inside
the allowed hours) and stops when playback starts; their failure records are cleared as for Generate now. The page
says how many are waiting. Test: a three-episode show removes 3 files, starts one and queues two (stand-in engine
that answers the health check).

## Run 200 — GPU engine: a job that raises SystemExit no longer stops every later job (2026-12-27)

Cleanup reviewed and fine: uploads removed after every job (failed and cancelled ones too), leftovers swept at start,
finished jobs pruned after 24 h. But the one worker thread caught only Exception: a SystemExit (or similar) from a
GPU/C library ended it, and every later job stayed "queued" forever while /v1/health still said ok, so the plugin kept
uploading into it until its 24 h queue limit. Now such a job fails and the worker goes on, and health answers 503
if the worker has stopped anyway (the plugin then waits as for an engine that is down). Tests: the first job raises
SystemExit and fails, the second is done; a stopped worker gives 503. Both fail on the old engine.

## Run 201 — a job ended by SystemExit counts as the engine's fault, not the video's (2026-12-27)

Job cleanup reviewed and fine: WaitAsync deletes the engine job whenever it gives up (failure, timeout, cancel), and
results are deleted after download, also when a download fails. But since run 200 the engine reports a job ended by
SystemExit or KeyboardInterrupt as failed, and the plugin's engine-fault pattern didn't know those words: three such
failures would have skipped the video for good. Both are now engine-side. Tests: two more cases in
Engine_side_failures_do_not_count_against_the_file.

## Run 202 — Make again removes a queued video's files only when the queue reaches it (2026-12-27)

Since run 199 a show's first episode is made right away and the rest wait in the automatic queue, which lives in
memory. But every episode's files were removed up front: a Jellyfin restart in between left the queued episodes with
no subtitles until the nightly run, and for good in a library excluded from it. Now Make again only counts what each
video would get; the first video's files are removed as it starts, and a queued video's when the queue reaches it
(after the work gate). A restart leaves the queued ones with their old subtitles. Test: a three-episode show removes
only the first episode's file at once. The removal when the queue reaches an item is not covered (the queue loop
needs the work gate and session manager).

## Run 203 — "work stopped" notifications: the same outage is told once, whatever job id it names (2026-12-27)

Notification length was already handled (cut at 1,900 characters, never inside an emoji; mentions off). But "Asubz
stopped" messages are limited to once per reason per 6 h, and some reasons name the job ("the engine cancelled job
<id>", "has not started job <id> in 24 h") or an amount ("Tried to allocate 2.00 GiB"): different every time, so an
outage sent one message per video. Reasons are now compared with 32-hex ids and numbers left out, and the list of
reasons is cleared past 100. Test cases added to the existing rate-limit test; they fail on the old code.

## Run 204 — a queued Make again episode keeps its files while the engine is down (2026-12-27)

Run 202's removal when the queue reaches an item came before the engine check: an engine that went down after Make
again was clicked left that episode with no subtitles until it came back (it is retried every so often). Now its old
files go only after the engine has answered, and the mark stays for the retry. The removal is now tested end to end:
the real queue and work gate, a stand-in engine that is up or down (SizeCheck, the wait between two looks at a new
file's size, is an init property so the test needn't wait 30 s). Up: the second episode's file is replaced; down: it
is kept. The down case fails with the old order.

## Run 205
The server never ran 0.6: after 0.6.0.0 (24 December) it loaded 0.5.14.0, after 0.6.2.1 (27 December) 0.5.18.0, and
both new folders were gone. Read from Jellyfin 12.4's own code (PluginManager.DiscoverPlugins, LoadManifest,
LocalPlugin.Compare) and the server's log and folders: a dashboard restart keeps the process, so every Asubz loaded
before keeps its DLLs locked (and ONNX Runtime's native library is never unloaded). Jellyfin's recursive delete of
such an old folder fails on the DLL but still removes meta.json. A folder without a manifest gets an id made from its
name (MD5 of "Asubz"), and 12.4 sorts plugins by name, then id, then version: that id sorts after Asubz's real one, so
the leftover, whatever its version, is the first enabled one from the end. It is loaded and every other Asubz folder is
deleted; the new version, not locked, goes without a warning. Both days match line by line (24 December: 0.5.14.0 had
no manifest, the deletes of 0.5.23.0 and 0.5.18.0 failed; 27 December: 0.5.18.0 had none, 0.5.23.0 and 0.5.14.0
failed). 0.5.23.0 has none now, so the next update would have been lost too.
Fix: at start-up, an older folder that can't be deleted gets a manifest with Asubz's id, its version and status
Deleted (unless it has one; an unreadable one counts as none, as for Jellyfin); the newest version then sorts first and
the old one is never loaded. The delete itself
now removes meta.json last, so a folder with a file still in use keeps it. Tests run 12.4's selection rule (and
master's id-first one) on the server's folders: it gives 0.5.18.0 and deletes 0.6.2.1, 0.5.23.0, 0.5.14.0 in the log's
order; after the tidy the next version is loaded under both rules. A version before this fix can't repair anything,
so the server needs its old folders removed once with the service stopped (README).

## Run 206
asubz.log's roll shifted the backups (.1 → .2, …) before moving the current file to .1. On Windows that last move
fails while another program has the log open without delete sharing (a log viewer, an editor), and the line still goes
into the current file, which stays over the limit, so the next line rolled again: each line while the log was open
shifted the backups once more and dropped the oldest, and after as many lines as there are backups all of them were
gone. Now the current file is moved aside (asubz.log.rolling) first; when it is held open nothing has moved. A roll
that stopped after that (a backup held open) is finished at the next one. Test: a reader holds the log open for five
lines, both backups survive, and the roll happens once it is closed; it fails with the old order.

## Run 207
Same gap as run 190, in the model files: a downloaded model file (.part) and a weight file rebuilt for Cohere (1.5 GB
.tmp) were renamed into place without being flushed to the disk, and both count as ready by their size alone. After a
power cut such a file can have the right size but unwritten content; the load then fails, the hash check deletes it and
it is fetched (up to 910 MB) or rebuilt again. Both are now flushed to the disk before the rename, as are the small
graph and config files written next to them. The download and build tests run through the changed code; a power cut
itself can't be tested.
Checked and fine: resuming downloads (range ignored by the server, a resumed part that doesn't verify), the state
files' load and save, the leftover .tmp of a subtitle that failed to be written (the caller removes it), the English
subtitle timing fix (its kept copy isn't an .srt, so it can't be taken for a subtitle).

## Run 208
The README still said to add a schedule to "Generate subtitles (Asubz)" if wanted, but since it got a default trigger
the task runs every night at 02:00 (the page and the log say so); the README now says the same. On the Maintenance tab
"Clear all" (failed items) and "Allow regenerating deleted subtitles" showed nothing when the request failed (session
expired, server restarting): the list just stayed as it was. Both now say they could not do it.
Checked and fine: the failure store (stamps, retry after an update, sidecar names of a longer-named video), the allowed
hours across midnight, the watching check, ffmpeg arguments (passed as an argument list, no file name inside a filter),
the next-episode order (a second copy of the same episode, double episodes), and the page's escaping of paths and errors.

## Run 209
Every check before work (new items, Generate now, Make again, the "Generate now" from a video's page, the scheduled
task) asked the engine only whether it was usable, and said "does not answer (start it …)" when it wasn't. The health
check also knows why: the engine answered and refused the API key, answered with an error code, or gave no answer. With
a wrong key the engine is running, so the advice sent the user restarting it for nothing. All five now say why
(EngineClient.Explain): a refused key is named as such with no advice to start the engine, anything else keeps
"does not answer" with the reason. Tests: a stand-in engine that refuses the key gets "rejected the API key" from
Generate now and Make again (and nothing is removed); an engine that isn't running still reads "does not answer".
Checked and fine: the job polling (a dropped status poll is retried, a forgotten job, the queue limit, engine-side
errors not counted against the video).

## Run 210
The plugin page's quality list ("how sure the speech model was", least sure first, to check those subtitles first)
was never pruned: a deleted video stayed on it, often near the top, until 2000 newer entries pushed it out. The
scheduled task now drops entries whose video is gone, next to its cleanup of subtitles whose video is gone, with the
same rule (PathCompare.IsGone: an empty folder may be an unmounted share and proves nothing). Test: a deleted video
leaves, one in an empty (maybe unmounted) folder and one that exists stay.
Checked and fine: file-name language tags, the refresh of one item and its other versions, library selection, the
burst limit (only videos count), the queue's release of an item after an error, the webhook body (Discord's length
limit, no mentions).

## Run 211
The cleanup of leftovers in the temp folder (at server start and before each task run: what a job cut off by a restart
left) removed only asubz-<id>.wav and .flac. Asubz also writes a video's own subtitles read out of it there
(asubz-<id>.srt, and .sup for Blu-ray image subtitles: up to a few hundred MB) and the timing check's audio
(asubz-sync-<id>.wav); those stayed for good. They are removed now by the same rule (our own name, older than 12 h).
The run-11 test had kept an .srt on purpose from before subtitles were read out; it now checks all five kinds and that
other names and extensions stay.

## Run 212
Whether the fix of run 205 also gets the server itself out of the trap: no. Jellyfin picks the folder to load before
any plugin code runs, and nothing in a package changes that choice (a new name or id would load two copies), so a
version from before the fix can't be updated past while a folder without a manifest is beside it. The server's
Asubz_0.5.23.0 is such a folder: installing 0.6.3.0 as it is would load 0.5.23.0 and delete 0.6.3.0. Giving that one
folder the manifest the fix writes (Asubz's id, its version, Deleted) is enough: a test on the server's exact folders
shows a restart before updating keeps 0.5.18.0, and installing 0.6.3.0 then loads it and deletes the old three. Also
found: the server's autoUpdate is false only because that manifest was made by Jellyfin for a folder that had lost its
own (Jellyfin's default is true); a fresh install of 0.6.3.0 gets true again.

## Run 213
Reading an .srt that isn't ours (the video's own English subtitles, Bazarr downloads): the timing pattern used \d,
which in .NET also matches other scripts' digits (Arabic-Indic, full width), and int.Parse with the invariant culture
then threw, so one odd line failed the whole video. It is [0-9] now: such a line is just text. The cues were sorted
with List.Sort, which is not stable past 16 items, so cues starting at the same time (a sign at the top and the
dialogue) could swap; the built-in transcriber sorted its words the same way, and Parakeet's times are whole 80 ms
frames, so two short words can start in the same one and could swap ("I'm a" → "a I'm"). All three sorts are stable
now. Tests: the odd timing line is skipped and the next cue read; 40 cues in pairs with equal starts keep the file's
order (both fail on the old code). The word sort has no test of its own (LINQ's OrderBy is stable by contract).
Checked and fine: the audio track choice and release-name language, the settings' numeric limits, the scheduled
run's loop (yield, outage, item limits).

## Run 214
First look at the server running 0.6.3.0 (21:25-22:19, 283 log lines, no warnings or errors): Jumanji transcribed by
Parakeet with 11 names fixed, burned-in lines read, lyrics and speaker dashes marked, shot-change timing; a run of
Punisher, Outlander and Yellowjackets episodes translated from their own English subtitles (5-9 s per language), the
forced track's lines and burned-in lines added. Two blemishes: the timing note said "best +0,08 s, fit 0.73": the
shift was formatted in the server's language (Swedish) inside an otherwise invariant line; and "1 lines of foreign
dialogue". The note is one invariant function now (tested under sv-SE), and the count says line(s).
Also checked: the server's engine setting (built-in) was already so under 0.5.18 that morning ("loaded the speech
model" at 14:22), so the update didn't change it; the speech model setting reads and saves correctly on the page.

## Run 215
Translation (now the server's most common path, from the videos' own English subtitles): a line with speaker dashes
("- Told what? - Anything.") was put in one translation unit with the line before it when that line didn't end a
sentence, and the translated words were dealt back out by length, so the dashes landed anywhere: "I never told -" /
"Told what? - Anything…", "So when I went down there - Did" / "you see him? - No…", "Well, - Yes." / "- No.". A line with
speaker dashes is its own unit now, in the plugin and the engine (translate.py, checked by hand with the models
stubbed). Tests: three such pairs keep each turn on its own dashed line (all fail on the old code), and a sentence over
two plain lines is still translated whole.

## Run 216
Following run 215: a translated two-speaker line whose turns don't each fit a line (a translation runs longer than the
English) was wrapped by length, putting the second dash mid-line ("- Hur gick det med mötet med / advokaten och banken
i morse? - Bra."), or, when too long for two lines, cut in two cues mid-turn ("- Ja. / - Nej, det tror jag inte alls
på," then "för han sa något…"). Such a line on screen for 2 × MinDur or more is now one cue per speaker when both
halves fit two lines (SplitLong, and _split_long in the engine, checked by hand). Turns that each get a line stay one
cue. Tests: both cases (the old code gives the outputs above), and the unchanged case.

## Run 217
The English subtitles' cleaning: speaker labels ("JOHN: Hi") go, and so did the first part of a title card, since
"LOVE IS BLIND: SWEDEN" (in a .bench file) looks like one and became "SWEDEN". In a file written in mixed case, a line
all in capitals after a label of two or more words is now kept whole (title cards: "CHAPTER ONE: THE FALL"); in a file
in capitals every line looks like that, so labels go as before. Over the 37 .bench SRTs the new rule changes that one
line only (the Family Guy file's 41 labels still go). Tests: title cards kept, labels before mixed-case or short
capital lines and empty sound descriptions still removed, a capitals file unchanged.

## Run 218
Subtitles in capitals (closed captions) are put in sentence case before translation (run 165). Every line of a cue got a
capital, also one going on with the sentence ("I WENT TO THE / STORE" → "I went to the / Store", which the model may
take for a name once the lines are joined); a sentence after a closing quote didn't ("HE SAID "RUN." THEN" → "then").
Now a line starts a sentence only after one that ended it, or with a dash, and closing quotes and brackets are passed
over. Names lost their capital ("Where are you, frank?"): the cast's roles (the list that fixes misheard names) now
get it back in the cast list's spelling ("Karen-Page", "McNulty"), asked for only when the file is in capitals. Tests:
the three cases, names restored as whole words only ("franklin" stays).

## Run 219
Re-checking runs 217-218. Run 217 judged whether a file is in capitals from its raw lines, tags and all: a capitals file
whose every line sits in "<font face="Arial" color="#ffffff">" counts the tags' lower-case letters and reads as mixed
case, so "MAN ON RADIO: STAY INSIDE." kept its label as if a title card ("Man on radio: stay inside."). The check now
uses the cleaned words (as the sentence-case step always did). Test: that file, read through the Reader, which fails on
run 217's code. Run 218's name step asks for the cast only for a file in capitals and can't throw (CastNames catches).

## Run 220
The "Check Asubz subtitles" task looks for lines out of order, but Srt.Read has sorted the lines it returns since 22
Dec (run 213 kept that, stable), so the check could never find one. It now reads the file in its own order
(Srt.Read(text, sort: false)). So the check never flags what Asubz writes today (it removes and remakes what it flags),
Srt.Write writes in start order always (stable): the English file goes out straight from the transcript after the
shot-change timing and the forced lines, and nothing else guaranteed it. The task has no schedule (run by hand), so
only a file that really is out of order gets remade, when the user runs it. Couldn't count such files on the server
(the SSH account can't read the shares). Tests: out of order and ends-before-starts found; Srt.Write's output never
flagged; the order test fails on the old check.

## Run 221
Sentence case for subtitles in capitals (runs 165, 218) and abbreviations: "I saw mr. Smith at the u.s. Embassy",
"Call the fbi and dr. Jones", "It's 9 a.m. On tv", "Ok, I'm in l.a. Now": an abbreviation's dot started a sentence,
and initialisms, titles and acronyms lost their capitals. Now initialisms are in capitals (a.m., p.m., e.g., i.e. as
written) and their dots don't start a sentence; titles (Mr., Dr., Sgt., …) get theirs and so does the name after them;
a short list of acronyms written without dots (FBI, TV, OK, DNA, NYPD, …) gets its capitals, as whole words only.
Tests: those four lines, and "okra" left alone.

## Run 222
Re-checking run 221's abbreviations: "I.d." and "He's a p.I. From D.C." (the "i" was already a capital when initialisms
were looked for, which only took lower-case letters), "st. Louis" (St. wasn't a title), "Mr. And Mrs. Smith" (the
word after a title was capitalised even when it was "and"), "ok'd" (an acronym followed by an apostrophe was passed
over). All fixed. Left: "5 P.M. THEN WE ATE" keeps "then" in lower case, since after an initialism a sentence may or may not
end and mid-sentence is the likelier. Tests: those six lines.

## Run 223
A forced English track's lines (the foreign dialogue in English: Dune's Chakobsa) went into the translations only:
the English file was written before them, with "burned-in lines are on screen in English already", true for lines
read from the picture but not for a subtitle track, so whoever picked Asubz's English file saw nothing in those scenes.
The forced track was also read only when translations were wanted. Now it is read when the English file is too, and
its lines go into the English file (a transcript's; burned-in lines still don't). "burned = forced" then shared the
list that burned-in lines were added to; it is a copy now. Tests: the English file has the forced line in start order,
and without one it is the transcript. README says so.

## Run 224
Re-checking run 223: a forced line the speech model also heard as English (half or more of its words among the words
kept near it) is dropped from the burned-in/forced list (NotHeard) so it isn't shown twice, but run 223 put the
forced list into the English file as read, before that step: such a line would be there twice. The English file now
gets only the forced lines NotHeard kept (Kept: same objects, by reference). Test: of a heard and a foreign forced line
plus a burned-in one, only the foreign line is kept for English.

## Run 225
Looked over the plugin page's API (all admin-only, inputs checked) and the GPU engine's endpoints (key compared in
constant time, upload names reduced to a short suffix): fine. The queue for new videos waits up to an hour for a
file to stop growing, and then made its subtitles anyway: a slow download written straight into the library got
subtitles for the part there so far, which stayed short for good (nothing remakes a file Asubz wrote whole). Now a
file still growing after the hour goes back to the end of the queue, for up to a day (24 such hours), and is made
as it is only after that. Test: a file never settled never reaches the engine over several rounds, and is made
once it settles; it fails with the new branch switched off.

## Run 226
Re-checking run 225: the queue does one video at a time, so a growing file put back for another hour of looks held
every new video behind it, for up to a day (before run 225: one hour, once). Now only the first round is the hour;
when a file found growing comes round again it gets two looks (a minute) and goes back behind the others, until a day
has passed since it was first found growing (time, not rounds), when it is made as it is. Logged once, not per round;
put back no sooner than the next size look, so a queue with nothing else in it doesn't spin. The record is dropped
when the video goes away meanwhile. Test: a file that never settles is made once the (shortened) limit passes.

## Run 227
Network-share safety of the cleanups: deleted-video subtitles, the quality list and the failure list all go through
PathCompare.IsGone, which counts an unreachable share (or an empty mount point) as not gone: fine. Speaker dashes
(skip sung and dashed lines, and lines whose text changed since): fine. The translation guards' clause retry (a long
sentence that came back with under 45 % of its words is translated again clause by clause) ran through the same
progress reporter as the first pass, so each language's bar reached its end and then went back and climbed again.
Only the first pass reports now (FirstReports). Test: with a retry, progress only rises and ends at 1.

## Run 228
Which English track is translated from: forced, signs/songs, commentary and Asubz's own files left out, text before
images, non-SDH before SDH: fine. But a track's language came only from its tag (or, beside the video, the file name):
an untagged track inside the video titled "English" or "Swedish" had none, so it was neither a source to translate from
nor counted as the Swedish subtitles the video already has (a second one was made). SubtitleNaming.Of now falls back to
the title for such a track, taking only a language named in full at its start ("English SDH", "Spanish (Latin
America)"), not a short code ("HI", "IT" are flags or words). Used by the English pick, the forced pick and the count
of existing languages. Tests: titles, the tag winning, and the English pick finding such a track.

## Run 229
The server overnight on 0.6.3.0: no warnings; the Generate task made 342 videos in its 6 hours, none failed, 2,971
left. Untagged Japanese anime (Naruto, Shippuden: hundreds of episodes) is transcribed whole by Cohere, ~2 minutes an
episode, before the language check skips it (57-61 % of the letters not Latin script). The skip is remembered, but
that's hours of the nightly window on videos that end up skipped. Now, with Cohere and untagged audio of 10 minutes
or more, 3 minutes from a quarter of the way in are transcribed first; twice the non-Latin threshold there skips the
video at once, anything weaker goes on to the whole video and its usual checks. Tagged audio and Parakeet (which
writes Latin letters whatever it hears) are not sampled. Tests: Japanese script stops it, English and a stray Japanese
word don't, too few letters say nothing, the slice is 3 minutes of audio of 10 minutes or more.

## Run 230
The Generate task: newest videos first (date added), then by path; every version of a film; the run limit stops
between videos; a watcher pauses and redoes the same video: fine. The timing check kept Yellowjackets' +0.44 s with
all 6 samples agreeing (fit 0.53 → 0.55): every file on the server shows a positive best shift (+0.08 to +0.44 s), which
reads as a lean of the method (speech probability against display times), not of the files, so the run-89 gain rule is
right to want a clearly better fit. The plugin page said other-language speech is found "by the audio's language
tag"; untagged audio goes by the release name too. Page and README corrected (README also mentions run 229's sample).

## Run 231
Song lyrics: the marking rules (3+ words, VAD under 0.2, drawn-out words, no "!") are as run 108 measured. Taking the
marks off before translation removed every "#" in the line, not only "#" used as a lyric mark ("# Happy birthday #"),
so "♪ We're #1 ♪" was translated as "We're 1" and "#blessed" lost its "#". Now "#" goes only at a line's ends, in the
plugin (Lyrics.Strip) and the engine (_strip_notes, checked by hand). Tests: "#1" and "#blessed" kept, "# … #" and
"#…#" stripped, ♫ stripped, "♪ ♪" kept as a sound (two fail on the old code).
Not settled: Jumanji (a CAM recording) got 89 lyric lines of 1,504; theatre audio may keep the VAD low under speech.
The SSH account can't read the shares to look at that file.

## Run 232
The PGS reader (Blu-ray image subtitles): resyncs on damage, checks every length against the buffer, caps the picture
size, keeps each display set's objects and palette as they were when it ended: fine. But a fade in or out is a new
composition (a new palette) per step, so one line became several pictures in a row, each read alone: the same text
several times, some a frame long, which the translations' reading-time step then stretched over each other. Pictures
read as the same text, one after another (under 0.1 s apart), are now one cue (ImageSubtitles.Merge). Test: a line in
four fade steps is one cue from the first start to the last end; the next line and the same words later stay apart.

## Run 233
Burned-in lines from video frames (BurnedIn.Lines): a misread frame doesn't split a line, a line split by misread
frames is joined again, the reading seen most often wins, the next line ends the one before: fine. Re-checking run
232: PGS shows one composition at a time, so merging the same text under 0.1 s apart only joins fade steps. A line
with no final punctuation gets a full stop so the translator takes it on its own (run 98); a line cut off with a dash
("I was gonna-") got "I was gonna-." and now gets the ellipsis subtitles write for that ("I was gonna…"), which also
ends a translation unit. Test added to the full-stop test.

## Run 234
Checked and fine: cue ends moved to shot changes (never too fast to read, never into the next cue, starts left with
the speech), the cast-name fixer, subtitle file decoding (BOM, strict UTF-8, else Windows-1252), the SRT reader's
block numbers and short milliseconds ("1,5" = 0.5 s), line wrapping, no cue time below 0. Run 229's sample is taken
from the whole audio (not only speech), so for every untagged English episode it adds 3 minutes of transcription,
about 7 % of a 45-minute episode. Once an untagged episode of a series is heard as English (under the non-Latin
threshold), the other episodes of that series go straight to the whole transcription (kept until Jellyfin restarts;
a series that turns out mixed only loses the shortcut, the whole-video check still runs). Films are always sampled.
Test: episodes are known by their series, films and episodes with no series by nothing.

## Run 235
The language of a subtitle file beside the video (SubtitleNaming.FromFileName): the last tag wins, ".hi/.sdh/.forced"
are passed over, title words aren't taken for languages. Jellyfin's other forced flag, ".foreign", wasn't in the
list, nor the number some tools add after the tag ("Film.de.2.srt"), so after them an upper-case tag
("Film.DE.foreign.srt", "Film.DE.2.srt") wasn't counted and Asubz would make a second German file. Both are now passed
over (numbers of one or two digits). Tests: those two (fail on the old code), ".sv.foreign", ".en.hi", and
"Film.Follows.2.srt" still no language.

## Run 236
Retrying failed and skipped videos (FailureStore): 3 attempts, a changed file starts over, a NAS that's offline keeps
the record, an update gives one more try, built-in-only skips don't hold for the GPU engine: fine. A skip as not
English remembers the subtitle files Jellyfin listed beside the video and is lifted when the folder differs (a new
subtitle to translate). Jellyfin 12.4 lists .ass .mks .sami .smi .srt .ssa .sub .sup .vtt (read from Emby.Naming.dll),
not .idx, but the folder count included a VobSub pair's .idx: such a video never matched, so its skip was lifted and
its audio read and transcribed again on every run. .idx is no longer counted (the .sub changes with it). Test: a
.sub/.idx pair matches what Jellyfin lists (fails on the old code). Old records with an .idx are looked at once more.

## Run 237
Audio track choice (StreamPicker): commentary and audio description last, an English track first for the built-in
engine, then the default flag, channels, order; Jellyfin's numbering of external files is undone for ffmpeg: fine.
The plugin's web endpoints all need an administrator: fine. Untagged audio goes by the release name, but only by the
language's English name: French releases write TRUEFRENCH, Spanish ones CASTELLANO or LATINO, so those were taken for
English and fed to the English model. They now count as French and Spanish (so with "other languages" on they are
transcribed in that language). Tests: the three words, in capitals and with a small i; "Latino Review" (title case)
stays nothing.

## Run 238
Which of the video's English subtitles is translated from (EnglishText.Pick): forced, signs, commentary and our own
files left out, text before images, plain before SDH, then default, then inside the file. Two gaps in the titles: a
full anime track named "Full (Dialogue, Signs & Songs)" was taken for a signs-only track (the word "Signs") and left
out, both as a source and when counting which languages a video already has; and SDH was only known by "SDH" in the
title, so "English (CC)" or "Hearing Impaired", flagged default, won over the plain track. A title with "full" or
"dialogue" is now dialogue unless it also says forced, commentary or karaoke; "CC" and "hearing impaired" mark SDH.
Test (fails on the old code): the full track picked over "Signs & Songs", "Signs & Songs" and "Full Commentary" alone
give nothing, a plain track over a default "(CC)", "Hearing Impaired" is SDH, "Accented" is not.

## Run 239
Webhook notifications (Notifier): sent in the background, 15 s timeout, refused messages logged, text cut under
Discord's 2,000 characters without splitting an emoji, no @everyone pings from file names, the same outage told once
per 6 hours: fine. The label of an episode ignored Jellyfin's end number, so a double episode ("S02E01-E02") was
announced as E01, and an episode whose series name Jellyfin hadn't filled in yet began with a space (" S01E03 · ").
Now "S02E01-E02", and the missing parts are left out. Test: a plain episode, a double one, one with no names.

## Run 240
The server (read-only, 29 Dec 00:20): Jellyfin auto-installed 0.6.4.0 at 21:27 on 28 Dec (meta.json Active, 0.6.3.0
Superseded) but the service has run since 21 Dec, so 0.6.3.0 is still loaded; no warnings; the Generate task fires at
02:00, not yet. "Make again" (AutoProcessor.RemakeNowAsync): only a video, season or show, the engine checked before
anything is removed, edited files kept, the first video at once and the rest through the queue: fine. But a show's
videos were in season order with specials (season 0) first, so the one made at once was a special and the specials
came before the series. Now S01E01 first and specials last (ShowOrder). Test: S1E1, S1E2, S2E1, then S0E1.

## Run 241
The check task's damage rules (SubtitleCheck.Problem): no lines, a line ending before or when it starts, lines out of
order, made before the 0.5.8.0 guards. Run 220 made the writer sort, so "out of order" can't come back from a remake;
"ends when it starts" could: a translation keeps the timings of the video's English subtitles, and a line of no length
there (to the millisecond) was written again by every remake, so each check removed and remade the file. Srt.Write
now leaves out lines whose end, written to the millisecond, isn't after their start (they show nothing), and numbers
the rest without gaps. Test: zero, backwards and sub-millisecond lines are left out and the result passes the check.

## Run 242
Cleaning a styled (ASS) source for translation: tags, \N and \h, vector drawings (run 154), sound descriptions, speaker
labels: fine. But fansub typesetting draws a sign in layers (a blurred border or glow under the text, the same text at
the same time, two or three lines), and each layer was its own line: translated two or three times and shown stacked
in the Swedish and Spanish files. Lines with the same start (to the hundredth of a second) and the same text are now
one, to the latest end, in the dialogue and the forced reader (EnglishText.Layers). Test: three layers of a sign are
one line ending at the last, the dialogue under it stays, the same sign later and a doubled "Yes." each once.

## Run 243
When a video's own English subtitles can't stand in for the dialogue (EnglishText.Unusable): under 30 lines, under 2 a
minute (forced or partial), ending before half the video, not English. Nothing caught subtitles made for a longer
video (a film's subtitles named after an episode, another cut), which were translated and laid over the wrong video
(the timing check keeps such a file as it is, as it keeps a good one). Now more than a fifth of the lines starting over
a minute after the video ends makes them unusable, and the video is transcribed instead. A speed difference the
timing check corrects (23.976 against 25 frames) puts about 4 % of the lines there. Test: a 110-minute film's lines
on a 44-minute episode are refused; 4.3 % longer, and the right length, are fine.
Not done: a wrong episode of the same length has no such sign; the timing check's fit could tell, but there are no
measured fits of wrong files yet to set a threshold by.

## Run 244
The server tonight (still 0.6.3.0: Jellyfin hasn't restarted since 21 Dec): the 02:00 run made 233 videos' subtitles
by 04:19, no warnings, nothing skipped. (Run 243's CI failure was GitHub's: an empty commit's run passed.) Finding
shot changes took 13-27 s on DVD episodes but 63 s on a 1080p episode, 98 s on a film and 259 s on Along Came a
Spider: more than transcribing it. Each frame is decoded at full size and shrunk to 160 px with the default (bicubic)
scaler. Measured three times each, interleaved: fast_bilinear makes it ~22 % faster on 5 min of 1080p H.264 (3.5 →
2.8 s) and on 2 min of 10-bit HEVC (3.8 → 2.9 s), with the cut times identical to the frame on both; skipping the
decoder's loop filter gains nothing (an 18 % first reading was noise). The argument test is updated.

## Run 245
Checked, no fault found: queueing the next episode when one starts (specials, other copies of the same episode and
double-episode files handled, excluded libraries and skips respected); the settings page's number fields (cleaned
before saving, the thread count capped at the machine's cores); position and italics marks taken off before
translating and put back. Added randomized tests where hand-picked cases could miss something: the split of a
translated sentence over its lines (3,000 cases, 1-4 lines, up to 500 words, lines of no length: every word once,
in order, no empty part while there are words enough), line wrapping (5,000: words kept, one break at most, 42
characters when the text can fit), and an .srt written and read back (500 files with italics, {\an8}, ♪, dashes and
lines that are only a number: the same times to the millisecond and the same text). All pass.

## Run 246
More randomized tests. Cleaning a subtitle line (EnglishText.Clean), 20,000 lines of words, speaker labels, dashes,
">>", sound descriptions, HTML and ASS tags, \N and \h, ♪ and #, with and without mixed case: cleaning the result
again changes nothing, and no tag, \N, \h or double space is left. Sentence case on capitals, 20,000 lines: a second
pass changes nothing. 5,000 damaged .srt files (bytes dropped, inserted, changed): decoding, reading (sorted and in
file order), writing, the check task's rule and cleaning never throw. One failure came up only for labels glued with
no space between them ("JOHN:MAN ON RADIO:MAN ON RADIO:"), which no subtitle has; the generator now spaces its
pieces. No fault found.

## Run 247
A randomized test of the whole translation step (CueTranslator.Translate), 2,000 subtitle files of 1-29 lines (some
overlapping, with italics, {\an8}, two speakers, ♪) through five stand-in translators: the same text, twice as long,
one word, nothing, and 30 long words. Every line ends after it starts, has at most two lines, keeps <i> before </i>
and {\an8} at its start, the lines stay in order from 0 s on, and the result writes and reads back. The GPU engine's
translate_cues gets the same test (1,500 files, in test_engine_text.py). No fault found.

## Run 248
Randomized tests of turning transcribed words into cues (CueBuilder.Build, 3,000 transcripts of 1-199 words with
pauses up to 4 s, short and long words, dashes): every word kept once and in order, no cue ending before it starts or
before 0 s, at most two lines, no line over 42 characters (two speakers may run the 8 over that run 167 allows), no
cue over 7 s, no overlaps. And of moving cue ends to shot changes (ShotChanges.Snap, 3,000 with up to 200 random
cuts): starts and text unchanged, no cue made shorter than 1 s (or than it was), none run into the next. No fault
found; the first failure was the intended two-speaker slack.

## Run 249
A randomized test of correcting a user's English .srt in place (SubtitleSync.Retime, 2,000 files: UTF-8 with a BOM,
UTF-16, Latin-1, LF and CRLF, accents, tags, "10:30" and "-->" in the text, shifts of ±2 s): the byte-order mark
stays, the text and every line but the time lines are unchanged, the times move by the shift. It found the run-213
fault here too: the time pattern used \d, which also matches other scripts' digits, so a UTF-16 file with a line like
"٠:٠٢:٠٣,٠٠٤ --> ٠:٠٢:٠٥,٠٠٠" made int.Parse throw and the correction failed (Srt.Read never took such a line for a
time line). Now [0-9] and invariant parsing. The rest of the plugin's \d patterns parse nothing or use TryParse.
(The test's own first failure: a culture-aware StartsWith("٠") matched "0"; it compares ordinally now.)

## Run 250
Text and numbers that depend on the server's language (the test server is Swedish): no culture-aware StartsWith,
EndsWith, IndexOf or Compare on strings (the two IndexOf hits are list lookups), no Parse of doubles without a culture,
every number in an ffmpeg argument or filter written invariantly, strings sorted ordinally, the engine client sends
JSON. A new test runs the steps that write files, ffmpeg arguments or log notes, or read names and release words
(SRT write and read, retiming, the timing note, shot-change arguments, file and release languages, sentence case,
cleaning, wrapping) under Swedish, Turkish (İ/ı), Arabic and German, and compares with the invariant culture: all
the same. No fault found.

## Run 251
The state files (StoreFile): written to a temporary file, flushed, the old one kept as .bak, then swapped in; a
damaged file is kept as .bad and the .bak used; every save of the three stores is under its lock: fine. Videos go
through one gate, one at a time, and inside it Asubz checks again what is missing (the other worker may have made
it). The skip list was only checked before the wait: when the nightly task and the new-video queue both had the same
video and one skipped it (not English, no speech) while the other waited, the other transcribed it whole to skip it
again. Now the skip list is checked inside the gate too. Test (fails on the old code): the gate held, the video
waiting, a skip recorded meanwhile, the gate opened: the video isn't done and the skip stays as it was.

## Run 252
Following run 251: the gate's other user, removing unused models, only takes the gate when it is free and unloads
nothing in use; every model taken from the cache (speech, translation, speaker, on-screen text) is held by a lease
while it works, so the idle timer can't unload it mid-video. The GPU engine's job queue: a job cancelled while
queued is never run and its upload is removed, finished jobs are pruned after a day, a stopped worker makes health
answer 503; the plugin's wait treats a vanished job (engine restarted) as the engine's trouble, not the file's, and
retries only polls that got no answer. The new-video queue drops a video removed meanwhile. No fault found.

## Run 253
Randomized tests of subtitle file names (SubtitleNaming): 20,000 video names made of words that look like languages
or flags ("It", "No", "De", "English", "Fr", "HI", "sdh", "es-MX", "(2020)", "S01E02", accents; dots, spaces or
underscores between them), each with a file Asubz writes for one of its languages, tagged .asubz or not: always read
back as that language, and .asubz only when tagged. And 20,000 names other tools give (code in lower or upper case,
a region, a 3-letter or full-name alias, then .forced, .SDH, .hi, .cc, .default, .foreign or a number): always the
right language. No fault found.

## Run 254
Removing our subtitles when their video is gone (CleanOrphans): only files that are ours and unchanged, and only when
the video is really gone (its folder still has other files, or the folder above does; a share that's offline or an
empty mount point is left alone): safe. But when a folder was moved or renamed ("Film" to "Film (2020)"), the
subtitles inside moved with the video, the old entries were forgotten, and at the new place our files counted as the
user's: never replaced when the video was upgraded, never removed with it, out of reach of "Make again". Now the
entries whose subtitle had gone too are kept for the session, and when listing finds an unknown subtitle where ours
would be, it is taken back as ours if it has the same language, exactly the text we wrote, and its video the same size
and modification time (a move keeps both). Test: a folder renamed with its English and Swedish subtitles: both ours
and current at the new place; a copy of the English text beside another video stays the user's.

## Run 255
Following run 254, the other lists after a folder is moved or renamed. The skip list (failures.json) is kept by the
video's path, so a renamed folder of videos skipped for good (not English, no speech) had every one transcribed whole
again, only to be skipped again: hours of CPU for a renamed anime folder. Now the scheduled task notes, once at its
start, the recorded videos that are gone, by file name; a video with no record whose name, size and modification time
match one of them takes over its record (then checked as usual: a changed video or new subtitles beside it still lift
the skip). Test: a skip follows its video to the renamed folder; a different video with the same name elsewhere is not
skipped. The quality list (the page's "check these first") still loses a moved video's line; it only feeds the page,
and comes back when the video is made again.

## Run 256
The plugin page's API: every endpoint needs an administrator, and none opens a path the page sends (clearing a failure
or a deleted subtitle only removes that key from a list). Fine. The skip list, though, never forgot a video that was
deleted: it stayed on the page's list of failures for good, and since run 255 the task looked at it every night. Now
the task notes when a recorded video is first found gone (not on a share that's offline) and forgets it after 30
days; a video that comes back or turns up moved meanwhile keeps its record. Test: gone on day 0, kept on day 29,
forgotten on day 31; a video still there is untouched.

## Run 257
Taking the audio out of the video (AudioExtractor) for every channel layout, tried with ffmpeg: layouts without a
centre channel (2.1, quad, 4.0) don't make the surround filters fail (the missing centre is silent, and the built-in
engine falls back to the front mix as it should); 6 channels without a layout get ffmpeg's default 5.1 order; a
stereo file that Jellyfin reports as 6 channels (so the surround filters are used) still gives the speech at the
expected level. Two ffmpeg tests added (2.1, and the wrong channel count); the rest were covered. No fault found.

## Run 258
The allowed hours (WorkGate.InWindow): [start, end) of the server's clock, start == end all day, start > end past
midnight, the page allows 0-23 for both; daylight saving only moves which hour it is: fine. But the scheduled task
looked at its run limit (6 h by default) before waiting for the allowed hours, not after: when the hours closed
mid-run, the run waited until they opened the next night, did one more video, and only then stopped, showing as
running all day meanwhile. The wait now gives up when the run's hours are used up (also when they run out while
someone is watching), and the limit is looked at again after it. Test: a wait ends, without going ahead, once the
limit is reached; a free gate still goes ahead.

## Run 259
Following run 258, the new-video queue after its waits (2 minutes to settle, up to an hour while a download still
grows, the allowed hours, someone watching: hours, all told). After them it looks again at what's missing and whether
the video is still there: fine. But "Process new videos" and the libraries left out were only looked at when the video
joined the queue: turning either off didn't stop the videos already waiting, nor their retries (still downloading,
not ready, engine down). Now they are looked at again before a video is made; "Make again" is the user's own request
and goes ahead. Test of the rule; two queue tests that turned new videos off and fed the queue by hand now leave the
setting on.

## Run 260
As run 259 for the scheduled task: it read the settings once, at its start, and a run lasts up to six hours. The
languages and the rest are read again per video inside ProcessAsync, but a library left out during the run was still
worked through, and switching between the built-in engine and the GPU engine (or to another engine address or key)
applied only to the next run. Now each video is looked at with the settings as they are then: one in a library left
out is passed over, and a changed engine setting makes the run use the new engine from there (a key that can't be
sent stops the run, as at its start; an engine that doesn't answer stops it at its first job, as before). Test of the
rule (the built-in engine with another address left in the box is no change).

## Run 261
Writing a finished subtitle (WriteSubtitleAsync): to a .tmp, flushed to the disk, then renamed without replacing
anything; a file already there is left alone; a folder that can't be written (or a full disk there) falls back to
Jellyfin's metadata folder; a .tmp left by a failure or a cancel is removed: fine. But a full disk (both folders, or
the temp folder the audio is read into, where ffmpeg says "No space left on device") was recorded against the video,
and after three nights it was skipped as if it were broken. A full disk now stops the run like an engine outage
(the video's record stays clean, the "stopped" notice is sent, new videos are retried for hours). Test of the check:
Windows' two disk-full codes, Linux's ENOSPC, ffmpeg's words, also wrapped; a locked file or a damaged video is not.

## Run 262
As run 261 for memory. The check before transcribing (free memory against what the video needs) stopped the whole
run when it fell short, also when it was only this video's length: a 10-hour concert needs about 4.7 GB with
Parakeet, and since the newest videos go first, one just added stopped every night's run at the same place and held
up the whole library. Now, when an hour-long video would fit, the long one waits for another run and the rest go
ahead; only when not even that fits does the run stop (the server is short of memory). Memory running out while a
video is transcribed (.NET's OutOfMemoryException, ONNX Runtime's "bad allocation" / "Failed to allocate") no longer
counts against the video either: it waits for another run and the loaded models are released. And a fault this
turned up: ItemNotReadyException thrown inside the video's work (this check, and run 124's engine that refuses every
language asked) went through the catch-all and was recorded as the video's failure too; it now passes through.
Tests of both rules.

## Run 263
The webhook notifications (Notifier): sent in the background with a 15-second limit, so a slow or dead webhook never
holds up the work; a bad address is refused before sending; a refused message is a warning (run 149); the "stopped"
message comes once per reason per 6 hours; the test button reports any failure. But a webhook that couldn't be
reached at all (wrong host, service down, no answer) was only logged at debug level, so notifications went missing
without a word. It is now a warning, at most once an hour (debug in between). Test: five messages to a host that
doesn't answer give one warning.

## Run 264
The server's 29 December run (still 0.6.3.0, Jellyfin not restarted since 21 December): 386 videos made, none
failed, stopped at the six-hour limit with 2,582 left. One line: an old Criminal Minds episode "skipped this run,
Jellyfin lists no audio stream for it (yet)". Jellyfin lists no streams at all when it hasn't read the file (or failed
to), and the refresh Asubz asks for (Default) only reads a file again when it changed, so such a video would be passed
over every night. Now, when no streams at all are listed, Asubz asks Jellyfin for a full refresh ("search for missing
metadata": the file read again, metadata and images kept): the scheduled task at once, the new-video queue from its
second try (a new file is usually read within minutes). A video with streams but no audio isn't read again. Tests of
both cases.

## Run 265
The Blu-ray subtitle reader (Pgs.Read, bytes straight out of video files) fuzzed: 1,500 streams of display sets
(composition, palette, objects, end) with random states, positions, cropping, object sizes up to 65535×65535, random
run-length data, segments cut short, garbage between them, missing ends, the file cut off and bytes flipped; and 300
of plain noise. Nothing thrown, every picture ends after it starts, its size matches its pixels, none is over the 4K
cap, and the picture prepared for the text reader has the right size. The first version of the test reached no
decoding at all (random object ids never matched), so it now checks that pictures come out. No fault found.

## Run 266
Odd values in the settings (a hand-edited file, an old version's): nulls for the speech model, engine address and key,
webhook, language and library lists; negative threads, limits and log sizes; hours out of range; the largest
numbers. All read without failing (clamped, or taken as "none") except one: the run limit in hours went through
TimeSpan.FromHours, and a limit above about 256 million hours (the page allows any number, typed to mean "never stop")
overflowed it, so every run failed before its first video. Now compared in hours. The engine's job timeout in minutes
can't overflow (the largest is about 4,000 years). Tests: every odd value through the code that reads it, and an
engine without an address is an outage, not a crash.

## Run 267
The GPU engine's address: trimmed, and always given a trailing "/" so an engine behind a proxy path keeps it; the
webhook's trimmed too: fine. Then the user's own English subtitle files that aren't .srt, through ffmpeg: .ass in
UTF-16, UTF-8 with a BOM and Windows-1252, and .vtt in UTF-8 with a BOM and Windows-1252 all convert. A UTF-16 .vtt
doesn't: ffmpeg refuses it ("Invalid data found when processing input"), so those English subtitles could not be
translated. Such a file now goes to ffmpeg as a UTF-8 copy in the temp folder, removed afterwards. Test (fails on the
old code): a UTF-16 .vtt, little- and big-endian, is read with its accents and curly quotes, and no copy is left.

## Run 268
After run 267's commit the Linux CI test step failed once and passed on a re-run with no change (as after run 243).
Six full runs here with four threads: no failure, so a race rather than slowness. Tests that set the plugin's global
settings (PluginWiringTests.EnsurePlugin) run one at a time in the "Plugin.Instance" collection; two classes added
since were outside it: GateSkipTests (run 251), which runs a whole video job with the GPU engine set, and
OddSettingsTests (run 266). Running beside the queue tests they could swap the settings under them (since run 259 the
queue reads "process new videos" again right before a video, so a swap to "off" makes a queue test pass its video
over). Both are in the collection now. Likely the cause, not proven: the CI log isn't readable without a login. Also
removed the null warning run 264 brought (AutoProcessor: a "?." on the refresher made the compiler take the field as
maybe null everywhere after it).

## Run 269
Following run 268, the tests' other shared state: the static timings (stall timeout, retry delays, the subtitle
read's yield check, the watcher hold) and the global log. Each is set by a test in the "Plugin.Instance" collection
or only makes another test poll faster, and is put back afterwards: harmless. A guard test now reads the test sources
and fails, naming the class, when one that calls EnsurePlugin (sets the global settings) is outside that collection;
checked by taking the attribute off GateSkipTests for a moment.

## Run 270
The server's 30 December run (02:00, 0.6.3.0 still loaded): 2,583 to do, nothing failed by 06:19. Criminal Minds
S05E09 "lists no audio stream" for the second night (what run 264 handles, once installed). Supernatural S09E06 was
set aside as "the file looks incomplete: 6:56 of audio in a 0:42:30 video". That check looks at the audio ffmpeg read,
and a read that breaks off on a network share can come out short just the same, after which a sound video was set
aside for good (until the file changes). It is now an ordinary failure: tried on three runs, then left until the file
changes (a truly cut-off file costs a few minutes of reading each time). The test of a partly downloaded video now
checks three tries before it is set aside.

## Run 271
Following run 270: videos that earlier versions set aside as incomplete are marked permanent in failures.json, so
the new rule wouldn't reach them (Supernatural S09E06 on the server among them). They now get the one try after an
update that ordinary failures get; failing again makes the record an ordinary failure (RecordFailure clears
Permanent), so it isn't tried again on every later update. Other permanent skips (no speech, not English) are as
before. Test: set aside by 0.6.3.0, still skipped by 0.6.3.0, tried once by a newer version, then skipped.

## Run 272
Following run 270: does a read that fails partway get noticed? Tried with ffmpeg: a file cut off ("File ended
prematurely") and one with a damaged stretch ("invalid as first byte of an EBML number") both end with exit code 0,
the first with a third of the audio, the second whole. A read error from the share would end the same way, and when
more than half the audio had come through (the incomplete check's limit), subtitles were made for part of the video,
recorded as done, and never made again. Now ffmpeg's error output is read too: "Input/output error", "I/O error",
"Connection reset", "Connection timed out", "Network is unreachable" make the read a failure (tried again on the next
runs). Damage ffmpeg reads past, including "Error during demuxing: Invalid data found", is left as it was. Tests of
the check, and a file with a damaged stretch is still read whole.

## Run 273
Run 272's check for the other ffmpeg reads. Taking a video's own English subtitle track out to translate it had the
same hole: a read that failed partway gave the subtitles up to there, they were translated and the video counted as
done. Now such a read fails, and as for any unreadable English subtitles the video is made from its speech instead.
The other reads lose little: shot changes (fewer cuts to time line ends to), the timing check's samples and the
burned-in text samples each skip a piece that fails. No new test beyond run 272's of the check itself (a fake ffmpeg
that exits 0 after an I/O error isn't portable between the Windows and Linux test runs).

## Run 274
The GPU engine's own audio reading: it reads only the finished upload from its own disk (an upload cut short is
removed, run 64), so a broken network read can't happen there: fine. Then correcting the user's English .srt in place
(run 158 on): the file as it was is kept as .asubz-original, but that copy was written each time, so a file corrected
a second time (a language added later, "Make again", a further shift found) lost its true original to the
once-corrected one. Now the kept original stays while it has the same lines as the file (only times differ); a file
replaced since by another (Bazarr fetched a new one) gets its own. Test: corrected twice, the original is still the
user's file; replaced, the new file's original is kept.

## Run 275
The page's "Check" of the subtitles Asubz made: it runs only on the button, stops when the page is left (the
request's abort token), and reads only Asubz's own unchanged files. It flags only what a remake would write
differently: no lines, a line ending before it starts, lines out of order, or a file from before 0.5.8.0's guards
against invented translations; overlaps aren't flagged (run 172), so checking can't remake the same file again and
again; and nothing is offered for removal that the Generate task wouldn't make again (language off, library unticked,
video skipped or gone). No fault found. Left alone: a .asubz-original (run 158) whose subtitle is later deleted stays
in the folder; finding them would mean listing every video folder over the share each night.

## Run 276
Following run 275: can a subtitle with no lines be written? Srt.Write drops lines with no text or no length, so a
translation that came back blank throughout, or an empty file from the GPU engine, was written as an empty .srt: the
check calls that damaged, and a remake gave the same file again. Such a language is no longer written; the video is
recorded as a failure ("the es subtitles came out with no lines"), so it is tried on later runs and then left (three
tries), and the languages that did come out are written as before. Test: a fake engine that returns an empty Spanish
file; Swedish is written, Spanish isn't, and the failure is recorded.

## Run 277
How the server's 30 December run ended: stopped at the 6-hour limit at 08:01 with 297 videos made, 0 failed,
2,284 left (about eight more nights at this pace). Mostly Supernatural episodes translated from their own English
subtitles, about 45 s each: some 30 s taking the subtitle track out (ffmpeg reads the whole file over the share, as
the tracks are interleaved), 2-3 s for the timing check, 5-8 s to translate. Die Hard with a Vengeance took 2.5 min,
most of it reading 57 s of non-English scenes for burned-in text. No fault found; nothing to speed up cheaply, since
reading the track is limited by the share.

## Run 278
Following run 277: taking a subtitle track out of a video reads the whole file over the share (about 50 MB/s on the
server), under a flat 10-minute limit. A file over about 30 GB (a 4K remux) went over it; its English subtitles
counted as unreadable, and it was transcribed from the speech instead: the file read a second time, and worse
subtitles than a translation. The limit is now 10 minutes plus a minute per 1.2 GB (20 MB/s): an episode gets barely
more, a 60 GB remux an hour. The size is the video's only (an external subtitle file is small; checking it first
opened the yield test's named pipe and took its one connection from ffmpeg, which that test caught). Test of the limit.

## Run 279
Following run 278, Asubz's other time limits against a large file. The audio read and the shot-change read stop only
when ffmpeg makes no progress for 5 minutes, not after a fixed time. The burned-in text and timing-check samples each
seek and read a short piece, 2 and 3 minutes allowed each, so the file's size doesn't matter. Shot changes are not
looked for in videos over 1080p (run 109). The GPU engine job gets 120 minutes of work, time in its queue not counted;
the upload is the audio (about 300 MB for four hours), under its 30-minute limit. No fault found.

## Run 280
Switching the ".asubz" tag setting: Asubz looks for its files under both names, so nothing is made twice: fine. The
GPU engine's uploads are removed when a job ends, fails, is cancelled or is cut short, and a crash's leftovers are
swept at startup: fine. A video replaced while its subtitles were being made (Sonarr upgrading it during the night's
run, which takes minutes for a transcription): the video's size and date were recorded when the subtitles were
written, so subtitles made from the old file were recorded as matching the new one and never made again, though the
new release can be cut or timed differently. The size and date are now taken before the work starts and compared
before writing; when they changed, nothing is written and the video counts as not ready (not a failure), so it is
made from the new file on a later run. Test with the fake engine replacing the video mid-job; it fails on the old code.

## Run 281
The built-in translator's length limits. Input is cut at 510 tokens (the models' 512 positions, with the language
token and the end), output is allowed 2.5 times the input plus 10, up to 512. Cues are translated in sentence units
of at most four cues (about 170 characters, some 50 tokens), so neither limit is reached by real subtitles; only a
single cue of 350 words or more would be cut. The translated words are spread back over the cues by length, each part
kept within two lines where the text allows (run 50). No fault found.

## Run 282
The plugin's CueTranslator is a port of the engine's translate.py, "keep the two in step", but only the translation
model's output was compared (TranslationParityTests, and only with reference files set). Read side by side, the
grouping into sentence units and the splitting back over the cues match, rounding and ties included, and both use
42 characters a line. Now checked for good: engine/tests/split_parity_cases.py writes the engine's answers to 600
seeded random cases (300 runs of cues to group, 300 translations to split, 51 of them too long for the balanced
split) to engine/tests/fixtures/split_parity.json. An engine test checks the file still matches the engine, and the
plugin's SplitParityTests checks the plugin gives the same answers. All agree; a four-cue cap changed to five on the
plugin side fails it.

## Run 283
Run 282's parity check extended to the guards around the translation model, also ported from the engine: sound-only
lines kept as they are, a "- Where? - Here." line split into its turns, turns into sentences, the model's output
cleaned and tamed (invented dashes, loops), and all of them together in guarded() with a fake model that reverses each
text's words (simple to write alike on both sides). 400 seeded texts, 400 output/source pairs and 100 batches, from
words picked to reach the guards (abbreviations, interjections, repeats, dashes, Spanish punctuation). All agree. The
fixture is now written compact (one line instead of 17,750).

## Run 284
The last step of the parity check (runs 282-283): whole translations of cues. 150 seeded runs of up to ten cues
(813 in all) with lines at the top, wholly in italics, song lines, speaker dashes, two-line cues, overlaps and short
and long lines, translated with a fake model (each text's words reversed, every third lengthened so long lines get
split). The engine's translate_cues, which applies the guards itself, against the plugin's CueTranslator.Translate
with the guards in the model call, as TranslateAll does. The 884 cues out (47 at the top, 90 italic, 106 sung,
109 with dashes, 503 on two lines) agree in times and text. So the two translators' handling of cues is now checked
end to end, apart from the models themselves (TranslationParityTests).

## Run 285
An item left open since run 254: when a video's folder is renamed, its subtitles are taken back as Asubz's (Adopt),
but the page's quality list lost the video's line: the Generate task drops lines of videos that are gone at the start
of the run (run 210), before the moved subtitles are found. Now the quality list keeps the lines it drops for the
session, and the subtitle store reports each move it recognises (old path, new path), so the line moves to the new
path and is saved. Test: a renamed folder, the task's order of cleaning, the line found under the new path, also
after loading again.

## Run 286
The other open item from run 254: the list of subtitles whose video and file were both gone (a moved folder) lived
only in memory, while their entries were forgotten on disk. A move that the night's run saw before Jellyfin had
scanned the new folder, or a restart before the moved video was listed, lost them for good: the subtitles counted as
the user's (never replaced on an upgrade, never removed with the video). The list is now saved beside the store
(moved.json) and dropped after 30 days. Test: a move seen by one store, recognised by a new one (a restart); and an
entry 31 days old is no longer recognised (29 days still is, checked).

## Run 287
Run 285's fix had run 286's gap: the quality lines held back for a moved video were kept only for the session, so a
move recognised after a restart (now possible, run 286) still lost the video's line. They are now saved
(quality-gone.json) with the time the video was found gone, and dropped after 30 days, as the moved subtitles are.
The quality test now recognises the move in a new session, and a line nobody comes back for is saved, then gone
31 days later.

## Run 288
The server's night run hadn't started (00:19), so the plugin page instead: every name and message from the server
(video names, paths, errors, library names, ids in attributes) goes through esc() before it enters the page, so a file
named like page code is shown as text: fine. One weak spot: the quality list called toFixed on a line's unsure share
without checking it; a line with none (null) would throw and leave the whole list empty. Today's code doesn't write
such a line (a transcription with no words is skipped before), so this is defence: the line now reads "no words to
rate". A page test checks the guard is there.

## Run 289
The night's run hadn't started (01:19). Subtitle files in wide encodings: only UTF-16 with a byte-order mark was
known. UTF-32's mark starts as UTF-16 LE's does, so such a file was read as UTF-16 (a null after every letter); and
UTF-16 without a mark passed as valid UTF-8 (its zero bytes are), so no time line was found and the user's English
subtitles counted as unreadable: the video was transcribed instead, and a timing fix found nothing to correct. Now
Srt.Wide tells UTF-16 and UTF-32 by their marks, and UTF-16 without one by its zero bytes (every other byte, in Latin
text). It is used to read, to give ffmpeg a UTF-8 copy of an external file, and to correct a file's timing in its own
encoding. Tests for six encodings (read and retimed, mark and length kept), and UTF-8 and Latin-1 files aren't taken
for wide ones; 8 of them fail on the old code.

## Run 290
Tonight's run (31 December, 02:00, 0.6.3.0 still loaded): 2,285 to do, writing steadily; Criminal Minds S05E09
"no audio stream" again. Naked Gun 33⅓ took 9 minutes: its English subtitle track was set aside as "they don't read
as English" and the film transcribed. That check (run 47, meant for Asubz's own garbled transcripts of One Piece and
Naruto) counts capitals mid-sentence, 0.13 and up meaning foreign; a comedy full of names, with lines that end without
a full stop (so each next line's first word counts as mid-sentence), can pass that on English alone. The track itself
couldn't be read from here (the ssh login has no access to the share), so it may also really be mislabelled. For a
video's own subtitles the capitals now count only when few of the commonest English words are there too (under 0.15;
English subtitles have 0.36-0.44, Swedish and Spanish at most 0.011): a real foreign track is still set aside either
way. The clean-up of Asubz's own old transcripts keeps the capitals test alone. Tests: English full of names and
without full stops passes, romanised Japanese is still set aside, ordinary English passes both ways.

## Run 291
More of tonight's run. Rick and Morty S02E05's "English [SDH]" track was also set aside as "they don't read as
English": a real case of what run 290 fixed. Three Bob's Burgers episodes had their English timing "corrected" by
+0.74, +0.92 and +1.80 s with fits of only 0.10-0.14 before and 0.17-0.21 after (4-5 of 6 samples agreeing). All 42
corrections in the server's logs (1,014 kept): 39 reached 0.29 or more, most 0.5-0.8, and a series' real shift is
steady (Futurama +0.5-0.8 s); only those three fell below, with shifts all over the place, where music under the
dialogue blurs the speech detection. A correction must now reach a fit of 0.25 (MinFit): so weak a match keeps the
timing as published, and every other correction on the server would still be made. Tests with the server's numbers
(two Bob's Burgers kept; Superstore, Futurama and Jersey Shore, the weakest accepted, corrected).

## Run 292
How often the "they don't read as English" check (run 290) misfired: in all the server's logs it refused 55 videos'
own English tracks, against 5 refused for other reasons: 15 Criminal Minds S14 episodes, about 30 Supernatural (S04,
S08-S10), 4 Rick and Morty, 6 Naruto ("English(SRT)"), Naked Gun 33⅓, and The Devil's Advocate (a Nordic release's
track 3). All were transcribed instead of translated from their subtitles. Measured on 46 local subtitle files: the
capitals score of real English reaches 0.112 (Family Guy), close under the 0.13 limit, so a show heavier on names
tips over it; and it doesn't tell Swedish or Spanish (0.02-0.09) from English at all. The common-word share does:
English 0.32-0.44 in every file, Swedish and Spanish 0.000-0.011. So run 290's rule accepts every English file here
and no foreign one. Those 55 videos keep their transcribed subtitles (not damaged); remaking them would now use their
own English tracks. No code change.

## Run 293
Following run 292's 55 videos: "Check and remake subtitles" now also finds Swedish and Spanish (all but English)
subtitles made from the speech, by a version up to 0.6.4.0 (whose check misfired), for a video that has its own
English text subtitles; the quality list tells how a video was made. Made again, they are translated from those
subtitles. Asubz's English file for such a video is left: the video has its own. A file made by the running version
is never flagged, so a remake can't come back on every check whatever the next version is called. Only with
"Translate from subtitles" on, and, as for every finding, only what the Generate task would make again. Tests: found
when the video has English subtitles and not otherwise; English, the running version's files and translations
already made from subtitles left; the version rule. Also: a nullable warning from run 287 in QualityStore.Moved.

## Run 294
The other refusals of a video's own English subtitles in the server's logs (run 292 found 5 besides the 55): At the
Place of Ghosts (a dual-language release, 135 lines in 89 minutes: the foreign parts only), Blade Runner 2099 S01E02
(a picture track read to 4 lines: signs), Naruto 093 (an 11-line file), Supernatural S09E06 (ends at 6:57: the file
is cut off, its audio 6:56 too, run 270). All right: those checks don't misfire. The Devil's Advocate (run 292) is a
Nordic release whose track 3 may well be Nordic text tagged English; run 290's rule decides that by its words.

## Run 295
The misheard-name fixing ("6 misheard character names fixed" on Naked Gun 33⅓). Names come from the cast's roles,
4 letters or more and not among the ~32,000 common words, so "Frank", "Dean", "Paul", "Baron" are never targets. A
heard word is changed only within 1 letter of a name (2 for names of 7 letters or more, and under half its letters),
never when it is a common word of 4 letters or fewer ("let's" became "Leto's" before run 179), a longer common word
only when the model was unsure of it (under 0.6), other words under 0.95; plurals ("the Harkonnens") and possessives
are kept. Two words are joined only when together they are a name. A low-confidence "castle" in Supernatural would
become "Castiel", more often right than wrong there. No fault found.

## Run 296
Tonight's run ended at the 6-hour limit (08:01): 296 made, 0 failed, 1,909 left. Its last 50 minutes went on One
Piece 831-853, untagged Japanese, each about 2.3 minutes (the server's 0.6.3.0 transcribes the whole episode) to be
skipped as not English. Run 229's 3-minute sample cuts that to about a minute, still reading the whole audio over the
share; with over a thousand One Piece and hundreds of Naruto episodes, many nights. Now a series whose untagged
episodes have turned out not to be English, three of them and none English, has its other untagged episodes skipped
unread. Tagged audio is decided by its tag as before; a series with an untagged episode heard as English is never
skipped this way; with burned-in reading on, the picture is still read. Such a skip rests on the series, not the
episode's own audio, so it gets one try after an update (the memory starts empty: three episodes a series are heard,
the rest skipped again). Tests: skipped after three, not for tagged audio, another series or films; heard once after
an update, while a verdict on an episode's own audio stays.

## Run 297
The order of the nightly run, with 1,909 videos left: newest additions first (by the day added), then by path, so
something added today is made today and a season goes episode by episode. That also suits run 296: a series' untagged
episodes come one after another, so its first three verdicts come before the rest are reached. New videos between
runs are handled as they arrive (AutoProcessor). No fault found.

## Run 298
A review of runs 280-296 before they reach the server. Run 290's common-word share only overrules the capitals test
(never adds a refusal), and both need 150 words; run 291's fit floor only withholds corrections; run 293's English
track picker leaves out forced tracks, so a foreign-parts track never counts as "has its own English"; run 296's
series skip applies to untagged audio only, never in the other-language path, and ends as run 229's sample verdict
does (burned-in reading included); run 286 rewrites moved.json at each clean-up, harmless; run 280 reads a share that
drops at the very end as "replaced": the video is redone later, harmless. No fault found.

## Run 299
The server's log since 27 Dec has no warning or error from Asubz. One film this morning took 15-19 s to write each
subtitle file. Across the log, consecutive writes take a median of 0.05 s; about 120 of 1,200 took 17-19 s, spread
over every share, so the delay comes from the network share at those moments, not from the plugin (a write is one
small file flushed, renamed and read back once). About 9 minutes a night; not worth changing.

## Run 300
How long reading the audio takes on the server (from "extracting audio" to the transcript, less the transcription;
the model loading falls in it too): 216 videos since 27 Dec, a median of 6 s, 12 s at the 90th percentile, against a
median of 112 s to transcribe. Four took longer than half their transcription (122-855 s), the longest an mp4 whose
audio is probably stored far from its video, so the whole file is read back and forth over the share. Rare, and the
work still finishes; no change.

## Run 301
The cost of run 293's Check finding on a large library: the cheap tests come first (not English, made by an old
version, made from the speech by the quality list), then the file's state (two stamps, as the rest of the Check
already does for every file), and the video's own tracks are looked up once a video, not once a language. A video
whose English track the new check still refuses (a Nordic track tagged English) is remade once: its new files carry
the running version and are never flagged again, whatever the next version is called. No fault found.

## Run 302
A fuzz of the subtitle reading: 40,000 inputs (random bytes, a good file with bytes changed, cut short at any point,
and with digits, colons, arrows, line breaks, byte-order marks and no-break spaces inserted) through the decoding,
the encoding guess (run 289), reading sorted and unsorted, writing, the timing correction's in-place retime and the
language check (run 290). None threw. The temporary test is not kept.

## Run 303
A fuzz of the five saved state files (generated, moved, failures, quality, quality-gone): cut short anywhere, bytes
changed, values replaced by null, wrong types, numbers too large, whole files of "null", "[]", "{}" and the like,
each loaded and used (checked, cleaned, recorded, skipped, moved). Damaged files were already handled (the .bak is
read, the bad file kept), and so were null fields. One fault: an entry of null ({"path": null}) loaded as is and
threw at the first look at it, in every one of the five. Such entries are now dropped on loading. Test: each file with
null entries loads and works (all five fail without the change).

## Run 304
The settings with odd values, after run 303's find. The hours of the time window are clamped to 0-23; a run limit or
items-per-run of 0 or below means none; the log size and backups are clamped (at least 1 MB, 0-20 files, sizes in
long); the engine's job timeout is at least 5 minutes and any int fits a TimeSpan; missing lists (more languages,
excluded libraries) count as empty; an engine address that isn't http(s) is refused with a message before a client is
made, and every place that makes one catches that (the scheduled task fails with the message, the settings page shows
it); the notification address is checked before use. No fault found.

## Run 305
A fuzz of the file-name handling: 60,000 videos and subtitle files with names built from dots, spaces, brackets,
language words and codes (en, eng, English, forced, sdh, asubz...), release words (DUAL, MULTi, NORDiC), accents,
CJK, zero-width spaces, path characters and no extension, through the language normalising, the language from a
track title, from a subtitle's file name and from a stream, Asubz's own file names, the release-name language and
the Asubz-file test. None threw, and every name Asubz makes, for every language with and without the ".asubz" tag,
reads back as its language and as Asubz's (or not) as it should. The temporary test is not kept.

## Run 306
A fuzz of the transcript-to-subtitles steps: 20,000 word lists of up to 60 words with zero, negative and 20 s
durations, words starting before the last one ended or minutes later, unknown (NaN) confidence, empty and
punctuation-only words, line breaks, music notes, italics and position tags, CJK and very long words. Through the
cue building, the name fixing, the language and quality shares, song marking, speaker dashes, shot-change snapping,
the translation splitting (with blank translations) and its clean-up, writing and reading back, and the forced lines
merge. None threw; every cue built or translated ends after it starts, has text and doesn't overlap the one before,
and a written file reads back with all its lines. The temporary test is not kept.

## Run 307
Run 306's fuzz on the GPU engine's copy of those steps (Python): 20,000 word lists of the same kinds through the cue
building, writing and reading back, and the translation of cues (with blank translations, the models stubbed as in
the engine's tests). None raised; every cue built or translated ends after it starts, has text and doesn't overlap
the one before, and a written file reads back with all its lines. The script is not kept.

## Run 308
Which readers of raw bytes have no fuzz yet. PGS pictures (run 265), subtitle text (runs 289, 302), the saved state
(run 303), cue building and translation splitting (CueFuzz, SplitFuzz, TranscriptChainFuzz, TranslatorFuzz, runs
306-307) are covered. The WAV reader only reads what Asubz's own ffmpeg has just written, and a short or damaged one
fails that video's attempt like any other read; the model files are checked by their hashes before use. No issues
reported on GitHub. Nothing to change.

## Run 309: settings page redesign
At the user's request. Layout: a side navigation on wide screens (a scrolling tab bar on phones), a page heading per
tab, settings grouped into cards side by side, dependent options indented and locked while the one they need is off
(timing check → .srt fix under "Translate from existing English subtitles", next episode under new videos), languages
as a grid, a save bar that says when something is unsaved and can discard it (Ctrl+S saves). Theme-aware: the bars take
the page's own background and a light Jellyfin theme gets lighter cards (the old page had dark colours fixed).
Overview: a status card with the nightly task's progress, quick actions, tiles, counts per language and a summary of
the setup with links to each setting. New buttons and what they need on the server: Pause/Resume (a saved setting the
work gate obeys: the task, new videos and the queue start nothing; the video in progress finishes; Generate now still
works), Run the nightly task now (POST Asubz/RunTask), Generate missing for a season or show (POST Asubz/GenerateAll:
the episodes missing subtitles, the first now, the rest through the queue even with new videos off; nothing removed),
Retry now / Open / Forget for each failed video and Make again / Open for each quality line (their library items are
looked up for the 40 rows shown), search filters and pictures, a filter for the quality list, the log downloadable.
Checked in a local preview with stand-ins for Jellyfin's API (dark, light, 390 px wide; a switched-off parent option,
Pause). Tests: pause waits; generate-all for a show starts the first missing episode, queues the rest, removes nothing,
and refuses a film or an unknown item. Not yet seen inside Jellyfin itself.

## Run 310: the new settings-page buttons reviewed
Read GenerateAll, Pause, RunTask, the row lookups and the page's save path. Saving the page re-reads the settings
before writing them, so it doesn't undo a Pause pressed after the page was opened. Generate missing counts a
language the user deleted as done, as Generate now does. A resume is noticed within the gate's one-minute check.
One fix: "Run the nightly task now" while paused said "Started" and then nothing happened, because the task waits at
the gate. The page now says it waits until background work is resumed.

## Run 311: the row buttons' library lookups
The Failed and Quality lists look up each shown row's library item for its buttons. A lookup that threw (a path the
library refuses, the database busy) broke the whole list, and because the Failed list was built lazily the error came
while the reply was already being written, so the page got a cut-off answer. Now a failed lookup only leaves that row
without buttons, and the list is built before the reply starts. Test: one row's lookup throws, the other's works.

## Run 312: a retried "Make again" or "Generate missing" video was left out
The queue dropped the mark saying the user asked for a video just before making it. When the video then went back in
the queue (Jellyfin hadn't read its audio yet, or the engine stopped answering mid-way), the retry was an ordinary new
video: with "Generate automatically for newly added items" off, or its library left out, it was "left out, the settings
changed". After Make again its own files had already been removed, so the video was left with no subtitles of ours.
Now those two retries keep the mark. Test: Generate missing on a show with new videos off, the queued episode isn't
ready, and it is still marked for its retry (it fails without the fix).

## Run 313: the settings page's listeners and timers
Every listener is attached once per page load; the 5-second refresh stops when Jellyfin hides the page; the Ctrl+S
handler only acts while the page is shown; saving reads the settings again first. One waste: a background browser tab
still asked for the status every 5 seconds, and for the whole log when it was open. Now a hidden tab asks nothing and
catches up the moment it is shown again. Checked in the local preview that the status still fills in.

## Run 314: "13 hours ago" and time zones
Start (Generate now, and the first video of Make again or Generate missing) never refuses, so no caller loses an
answer. The page's "ago" texts (the nightly task's last run) parse the server's time; one sent without a zone is
read by browsers as local time, so it was off by the browser's UTC offset. The server now marks the task's time as
UTC, and the page reads any zone-less time as UTC. Checked in node in a non-UTC zone: before, 3 hours ago showed as 4.

## Run 315: left-out libraries, and the log download
Left-out libraries are stored by id (so a renamed library stays left out), parsed in either GUID form, and a video in
several libraries is made if any of them is on. Nothing wrong there. The log's "Download" fetched the same last 300
lines the page shows, not much use for a bug report. It now gets the whole log: the rolled files oldest first
(asubz.log.2, .1), then asubz.log (up to size × (backups + 1), 15 MB with the defaults). Test: the order, a half-rolled
file left out, and the page's view still 300 lines.

## Run 316: whole-file reads
No TODOs left in the plugin. Of the whole-file reads, the state files, models and our own subtitles are small or ours;
the allowed-hours check, the English-file timing fix and its kept original hold up. One gap: a subtitle file beside the
video (.srt, or .sup for Blu-ray image subtitles) was read into memory whole, whatever its size, so a huge file with a
subtitle's name would take the shared server's memory. Past 50 MB for an .srt or 1 GB for a .sup it is now skipped as
unreadable ("too large to be a subtitle file"), and the video is transcribed instead. Test with a sparse 50 MB file.

## Run 317: secrets in the logs
Looked for the webhook address (a Discord or Slack webhook's path is its password) and the engine key in log lines.
The notifier logs only the status code of a refusal or the network error, which names the host, not the path;
HttpClient's own request lines are below Jellyfin's default level for System. The engine key goes in the X-Api-Key
header, is never logged by the plugin or the engine, and the engine compares it in constant time. Nothing to fix.

## Run 318: "Get the next episode ready"
The next episode is the first after the playing one's last number (a double-episode file covers both), in season
then episode order, across into the next season; another copy of the same episode and specials are not "next"; it
is queued only with new videos on, its library in, not skipped for failures and missing a language, and without the
settle wait. All right. A doc comment of WantsNextEpisode had drifted onto NextEpisode; moved back.

## Run 319: the nightly task's loop
Read GenerateSubtitlesTask end to end. Newest additions first, a season in path order; the per-run limit takes the
newest; the run limit also ends a wait for the allowed hours (or a Pause); libraries left out and an engine switched
during the run apply from the next video; a video stopped for someone watching is redone; a video not ready yet is
left for the next run (and Jellyfin asked to read it again when it had no streams); one unreadable video is logged and
left out rather than stopping the run; an engine outage ends it as failed with the reason on the dashboard. A video
deleted mid-run counts as a failure, and its entry leaves the failure list 30 days after the file is gone (NoteMoved).
Nothing to fix.

## Run 320: the engine's jobs and uploads
A job cancelled while queued has its upload removed unprocessed; a failed or dropped upload leaves no partial file;
uploads left by a crash are swept when the engine starts; anything a GPU library raises fails that job, not the worker;
finished jobs are forgotten after 24 hours or when the plugin deletes them. One gap: the upload's extension came from
the client's file name unchecked (".srt" means only translate). On Windows "a.srt:x" wrote an NTFS alternate data
stream and left an empty file behind. Now only letters and digits, 1 to 7 of them, are kept; anything else gets no
extension. The plugin's names (.flac, .srt) are unchanged. Engine test for the names.

## Run 321: the plugin's side of the separate engine
The engine job is deleted on every way out (done, failed, timed out, cancelled, a result that can't be fetched); one
dropped status poll is retried; waiting in the engine's queue doesn't count toward the job's time limit; the engine's
own trouble (GPU memory, models, disk) stops the run without blaming the file. One mix-up: fetching a finished job's
subtitles in a language it didn't make answers 404 "language not produced", and every 404 was taken as "the engine no
longer knows this job (was it restarted?)", which stops the whole run. Now that answer fails only the video (and, for
the video's own English subtitles, falls back to sending the audio as other job failures do). Test with both 404s.

## Run 322: the refresh after writing, and the versions lookup
Refresh asks Jellyfin for a normal refresh of the one video (no images), which picks up the new files; ReadAgain
reads the file's streams again and keeps the metadata and images. Both right. WithVersions, which the nightly task
runs over every video in the library to find other versions (1080p and 4K files shown as one film), looked each
version up unguarded: one lookup that threw ended the run before its first video. A version that can't be looked up
is now left out. Test: a throwing lookup for one version, the linked version still found.

## Run 323: the nightly task's other per-video checks
Over the whole library the task checks each video's file, failure record, library and missing languages: all guarded
(File.Exists doesn't throw, the failure store's file stamp and save are guarded, the library check and the missing
check catch and leave the video out). One unguarded call: the start-of-run clean-up of subtitles that read like
another language looks each video up and refreshes it, and a throw there ended the run. Now it is logged and the
video stays listed until Jellyfin's next scan. No test: the whole run has no harness, and the guard is a plain catch.

## Run 324: a refused refresh counted a finished video as failed
The refresh that tells Jellyfin about new files comes after they are written, inside the same try as the work: a
refresh Jellyfin refused (shutting down, say) made the nightly run count the video as failed, the queue log
"auto-processing failed" and Generate now "generating now failed", though its subtitles were there. Refresh and
ReadAgain now never throw: a refusal is a warning in asubz.log, and Jellyfin's next scan lists the files. This also
covers run 323's spot. Test: a provider manager that throws, both calls made, neither throws.

## Run 325: writing subtitle files
WriteSubtitleAsync writes a .tmp, flushes it to the disk, then renames it without replacing anything; a file already
there is left as it is; a media folder that refuses the write (read-only share or volume) sends it to Jellyfin's
metadata folder for the item; ProcessAsync's finally removes any .tmp left in either place; the record of what was
written is saved through the guarded state file. A file that appears between the check and the rename makes the
rename fail and the video count as failed once, which is the safe side. Nothing to fix.

## Run 326: failure messages to the webhook
"Stopped" messages were already limited to once per reason every 6 hours; "could not make subtitles" messages had no
limit. A share that drops mid-run fails every video after it with the same error, one message each, and Discord
refuses past about 30 a minute. Now at most 10 failure messages go out in any hour; the tenth says more are held back
and where to see them (Maintenance → Failed items), with the error shortened so the length limit doesn't cut the
note. "Written" messages are not limited. The settings page says so. Test: 15 failures in 15 minutes give 9 sent,
the tenth with the note, 5 held; an hour after the first, one is sent again.

## Run 327: the page's numbers against the code
The hints match the code for the failure limit (3), the quality bands (under 4 % good, over 8 % worth a look), the
engine retry (every 10 minutes for 6 hours), a silent player (10 minutes), resuming (within a minute) and the new
failure-message cap. Out of date since Cohere became the automatic choice: the overview said the first video downloads
"about 870 MB" (Parakeet's sets), and the README asked for 1 GB of disk and 1.5 GB of RAM. Cohere is about 3 GB on
disk and 1 GB more memory. Both now give the two figures and which one applies.

## Run 328: "Check and remake"
The check reads only files that are still as Asubz wrote them, flags damage (no lines, a line ending before it starts,
lines out of order) and files made before the guards of 0.5.8.0 or set aside by mistake before 0.6.5, and keeps those
that wouldn't be made again (language off, library unticked, video skipped). Two unguarded library lookups: one in
Remakeable, used by the Check button and the task, where a throw broke the whole check; one in the task after removing
the files, before it queued the nightly task, so a throw there left the videos without their removed subtitles until
the next night. Now a video that can't be looked up is kept as it is, the nightly task is queued first, and the
refreshes are guarded. Test: two findings, one lookup throws, the other is still remade.

## Run 329: the remaining library lookups
Listed every FindByPath, GetItemById, GetItemList and GetCollectionFolders. Guarded now, or inside a per-video catch:
the row buttons, the versions, the library check, Remakeable, the clean-up refreshes, the queue's item, the subtitle
search. The rest answer a user's own action (Generate now, Make again, Generate missing, the search dialog's
download), where an error shows on the page. One left: the check for translations made from the speech though the
video has its own English subtitles looked the video up and read its streams unguarded, so a throw broke the whole
"Check made subtitles". Now such a video counts as without its own English. No new test: that check skips files the
running version made, which is all a test build can make through this path.

## Run 330: "Remove unused models"
Takes the generator's lock without waiting, so it refuses while a video is being made (a model in use or downloading);
lets go of loaded models first; deletes only whole folders directly under the models folder. Kept: the speech model
the settings choose (both under Automatic, Parakeet being the fallback when memory or disk is short), the translation
models of the languages on, the speaker model with speaker dashes on, the text reader with burned-in or image subtitles
on, and the other-language models with that setting on. Cohere's rebuilt weights sit in its own folder; the voice
detector is built into the plugin. Nothing to fix.

## Run 331: model downloads
EnsureAsync checks the free disk for what is still to come (a .part counts for what it holds) before the first byte;
each file goes to a .part, resumes with an HTTP range, starts over when the server ignores the range or a resumed file
doesn't verify, stops at the pinned size, is checked against its SHA-256, flushed to the disk and then renamed; a
read that delivers nothing for the stall limit is a timeout; interruptions are retried with a growing pause; one
download at a time. Nothing to fix.

## Run 332: a model that won't load
Loading a model that fails stops the run (EngineUnavailable) and removes the files that fail their SHA-256, so the next
run fetches them again, instead of counting the failure against every video (run 48: three runs of that marked the
whole library as failed). That held for ONNX, data and number-format errors. A damaged config.json or vocab.json (the
translation models and Cohere parse them) throws a JSON error or a missing-field error, which went past: each video
failed in turn. Both now count as a model that won't load. Test: the translation model's loader on a cut-off and on an
empty config.json; a share error is still not the model's.

## Run 333: building Cohere's weights
Each weight file is rebuilt from model.safetensors into a .tmp, removed on any failure (disk full, cancelled, damaged),
checked against its recipe's SHA-256 and size, flushed and renamed; the graphs and asubz_cohere.json are written only
when changed. The caller turns a damaged-data error into "the download is fetched again". A header that didn't parse
as JSON (or lacked a field) threw a JSON or missing-key error instead, which went past that: each video failed in
turn and the bad download was never fetched again. Those now count as a damaged header. Test: a cut-off header gives
the damaged-data error and leaves no .tmp.

## Run 334: number settings out of range
On the server every number is held in range where it is used: threads at most the CPU's cores, hours clamped to 0-23,
the log size at least 1 MB and backups 0-20, the run limit in hours (run 266), a per-run limit of 0 meaning none. On
the page, a number above int.MaxValue (a run limit of 99999999999, say) went into the settings as it was, Jellyfin
refused the whole save, and nothing on the page said so: it kept "Unsaved changes". Numbers are now capped at
int.MaxValue, and a save Jellyfin refuses says "Not saved" and to try again. Checked the parsing in node (huge, negative,
text, empty).

## Run 335: new-video events
ItemAdded queues a new video only with new videos on, for a real movie or episode file in a library that is ticked;
each once (a scan sends several events per item), and past 20 in 30 minutes the rest are left for the nightly task.
ItemUpdated requeues a video replaced in place (Radarr/Sonarr keep the name) only when one of our subtitles belongs to
the old file; our own refresh after writing lands there and finds nothing. Jellyfin catches a handler's error itself,
so neither can disturb a scan. Run 334's commit passed CI (checked once the API limit reset). Nothing to fix.

## Run 336: the next episode
When an episode starts playing, the one after it (season then number; another copy of the same episode, the rest of
a double-episode file and specials don't count) is queued without the settle wait, if automatic work and the option
are on, its library is ticked, it hasn't failed for good and it lacks subtitles; one lookup error is logged and
ignored. With "Wait while someone is watching" on (the default) the work itself waits until playback stops, as the
option's hint says; the Overview summary said "readied while watching" regardless. It now says "once playback
stops" when that option is on. Whether the next episode should be made during playback is a trade-off against a
smooth stream, left as it is.

## Run 337: the SRT writer
Lines go out in start order, empty lines inside a cue are dropped (a blank line would end the cue early), and a cue
with no length to the millisecond is left out. Timestamp had no floor: a time before zero came out as
"00:00:00,-200", which players reject. The timing fix clamps its results, but a line copied or shifted elsewhere had
nothing stopping it. Times before zero are now written as zero, and a line wholly before the start then has no length
and is left out. Test: a cue before the start is dropped, one across it starts at 00:00:00,000, and no minus sign is
written.

## Run 338: reading subtitle files
Decode takes UTF-8 with or without a mark, UTF-16 and UTF-32 by their marks or UTF-16 by its zero bytes, and falls
back to Windows-1252 for older files. Read takes CRLF, CR or LF, missing or wrong block numbers, "." or "," before
the milliseconds and one or two digits of them (".5" is half a second), blank lines inside a block, and a line of
dialogue that is only a number; only ASCII digits are read, so other scripts' digits can't throw. Sorting keeps the
file's order for cues that start together, and the check task reads the file unsorted. Nothing to fix.

## Run 339: cleaning temporary files
At server start, files in Jellyfin's temp folder are removed only if they carry Asubz's own names (asubz-<id> or
asubz-sync-<id> with a real id), are audio or subtitles (.wav, .flac, .srt, .sup) and weren't written in the last
12 hours; a file in use is left. A failed job deletes its own files, trying again for a few seconds while a virus
scanner holds one. The .asubz-tmp beside an English file being retimed is written whole and then renamed over it;
one left by a crash is overwritten by the next correction, and Jellyfin doesn't list it. Nothing to fix.

## Run 340: checkboxes drawn over their names
Seen on the server (screenshots from the user): under "More languages" and in the Libraries list, each box sat on
top of the first letters of its name. The three main languages were fine. Those are wrapped in Jellyfin's
checkboxContainer, which carries the tile's padding; the others were bare labels, and the tile padding put on them
replaced the left room Jellyfin's label keeps for the box. All of them are now wrapped the same way, and the rule
for bare labels is gone. The local preview doesn't load Jellyfin's checkbox styles, so this is to be confirmed on the
server.

## Run 341: the settings page, rendered with Jellyfin's own styles
The local preview used stand-in styles, which is how the checkbox bug of run 340 got past it. It now loads the web
client's main, form and dark theme style sheets from the server (read only) and upgrades the emby-* elements the way
the web client does. Every tab looked over at desktop width and at phone width (the headless browser can't go below
482 px wide; only the tab strip, which scrolls, is wider there). Found and fixed:
- Nightly task: "Stop a run after (hours)" wraps to two lines, so its box sat lower than "Max items per run"'s. The
  paired fields now share label, box and hint rows (CSS subgrid, where supported).
- The Save bar ("All changes saved") showed on Overview, Generate and Maintenance, which have nothing to save. It now
  shows on Engine, Subtitles and Automation, and on any tab while changes are unsaved.
- A search that failed left the last results up without a word; the quality and failed-items lists stayed empty.
  Each now says it failed.
Seen but not changed: the Maintenance badge counts the skipped items, the Overview tile all failed ones ("12 ... 4
skipped for now"); the badge is what needs attention.

## Run 342: the page after an action
Looked over, with Jellyfin's styles, what only shows after a click: search results (wide and narrow), a check of the
made subtitles, and the log opened. All laid out right. But the Maintenance tab holds two settings at its foot (log
size, old log files kept), and run 341 had hidden the Save bar there: a change still brought it up, but the tab gave
no sign that those fields are saved with the others, and the sidebar note named only Engine, Subtitles and Automation.
The bar shows on Maintenance again, and the note names the log settings.

## Run 343: Jellyfin's other themes
The page looked over in all six of the web client's themes (dark, light, Apple TV, Blue Radiance, Purple Haze,
Windows Media Center), with their style sheets from the server. Light and dark pages both read well; the page tells
them apart by the background's brightness. One fault: the Save bar is sticky and takes the page's background colour,
found by walking up from the page, but the walk stopped below <html>. Windows Media Center sets its colour there
(under a gradient), so nothing was found and the bar fell back to near-black on the blue page. The walk now includes
<html>. Seen but not ours: in the light theme Jellyfin's own text boxes have almost no border.

## Run 344: the page's other states
The Overview looked over paused, with the engine unreachable, idle and working. Each shows its own banner, status
pill and tile texts (paused: Resume in the header and on the tile; an engine fault: the engine's own error and
"Remote" for models). One wording fault: the pause tile said "The video in progress is finished" even with nothing in
progress. It now says "Nothing new starts; a video being made is finished", true either way.

## Run 345: keyboard and labels
Jellyfin's style sheets remove no focus outline, and the page sets none to none except inside the search box, whose
frame lights up instead; a focused tab, tile or row button shows the browser's ring (checked in the preview). Every
button that is only an icon (open in the library, remove from the list) has a title; every field has a label tied to
it. Ctrl+S saves only while the page is shown; Enter in the search searches at once. Nothing to fix.

## Run 346: log size and "Download"
The log file size had a floor (1 MB) and no ceiling. A large one (the page took anything up to int.MaxValue) kept a
single file growing for good, and "Download" read every log file whole into one string while holding the log's lock,
which every line written waits on: with 2000 MB and 20 old files, tens of GB inside Jellyfin's process while all work
stood still. The size is now 1-100 MB (clamped on the server, max on the page, named in the label), and the download
holds the newest 64 MB at most, with a line at the top saying older lines were left out. Test: a limit of 30 bytes
keeps the newest lines whole, drops the one it cuts into, and adds the note; under the limit nothing changes.

## Run 347: webhook notifications
Sent in the background, so a slow or dead webhook never holds up a video; each post gives up after 15 s. The address
is checked first (http or https, a host). Text is cut at the services' limit without splitting an emoji, mentions are
switched off (a file named "@everyone" pings nobody), failures are held to 10 an hour with a note on the last, the same
"stopped" reason is sent once in 6 hours, and an unreachable or refusing webhook is a warning in the log at most once
an hour. The test button reports the answer or the error. Nothing to fix.

## Run 348: what the open page costs, and what it misses
The status the page asks for every 5 s is read from memory (copies of the made and failed lists, the queue, the
task's state): no library query, no disk. But the engine was asked only when the page opened (and on Check or
Save), so a page left open kept saying "Idle" after a separate engine went down, or "Models to download" after they
had arrived. It is now asked once a minute while the tab is shown, and again when a hidden tab is shown. Checked in
the preview: two engine checks in two minutes.

## Run 349: the minute's engine check
Since run 348 the open page asks the engine once a minute. A separate engine that doesn't answer holds the request
for up to 60 s (the short timeout), so checks could overlap. The engine client comes from Jellyfin's HTTP client pool
(no socket per check). A check now starts only once the last one is answered. In the preview, with an engine taking
90 s: two checks in four minutes, never two at once.

## Run 350: how the records are saved
The made, failed and quality records are saved under their store's lock, written whole and flushed to a .tmp,
the file before kept as .bak, then renamed over; a damaged file is kept as .bad and the .bak read instead; an entry of
null is dropped. A save that fails keeps the state in memory and never fails the finished video. That held for disk
errors only: a value JSON can't hold (NaN or infinity in the quality record) throws from the serializer, and would
have gone up through the video just made. None is made today (the share is only taken with words to count), but the
save now holds to its promise for those too. Test: a NaN entry stays in memory, the file is left as it was, no .tmp.

## Run 351: "Generate missing" given the wrong thing
Anything but a season or show is refused with a reason (one video: use Generate now); an id not in the library is
"item not found"; a show with nothing Asubz can process, or with every episode done, says so; a separate engine that
is down is checked before anything is queued. The episodes go in watching order (specials last), each version of a
multi-version episode once; the first starts now, the others are queued as asked (kept through retries, run 312).
Working out what is missing reads the library's stream list and asks only whether files exist, which can't throw on a
share that is down. Nothing to fix.

## Run 352: one set, from Asubz's own English (the user's choice)
A film whose Swedish and Spanish had been translated from its own English track had subtitles missing at the start,
and its Asubz files didn't match each other: the English came from elsewhere. The user chose: every video gets
Asubz's full set, whatever subtitles it already has, all translated from Asubz's own English; the others stay to
switch to. Now:
- only Asubz's own files count as having a language. A file Asubz doesn't know counts only at the path Asubz would
  write (the .asubz tag off), so it is never overwritten; a user's Film.en.srt beside a tagged set no longer stops
  the English (the other-tag path was looked at as well, which would have kept most videos from their English).
- the video's own English subtitles are the source only when the speech can't be transcribed (a language the built-in
  engine doesn't know); then the English file is made from them too, so the set is whole. The GPU engine, which
  transcribes every language, always gets the audio.
- "Check and remake subtitles" lists translations made from a video's own English where the speech is transcribed;
  made again, they come from Asubz's own English. The check for translations wrongly transcribed before 0.6.5 is gone.
- the setting is now "Use a foreign film's English subtitles"; page, README and messages say so.
The GPU-engine tests now send a few seconds of tone, as the engine always gets audio. 707 tests pass.

## Run 353: the new set's edges
The Subtitles tab still said a language that already has a subtitle is skipped; since 0.7.0.0 every video gets
Asubz's set whatever it has, so the hint says that now. Looked over: the nightly task's time limit and "Max items per
run" still bound the large queue the change makes; a foreign film whose own English can't be read is skipped as
before (burned-in English looked for first); a video with the .asubz tag off and its own Film.en.srt gets only the
translations, made from Asubz's transcript. Lookups per video are fewer than before: a file Asubz doesn't know is
only looked for at the path it would write.

## Run 354: a new English leaves old translations behind
Seen on the server right after 0.7.0.0: "Generate now" on a film whose Swedish and Spanish had been translated from
its own English track made only what was missing, the English, now from the speech. The translations stayed as they
were, so the set disagreed, and the job's quality record ("transcribed") replaced the one ("subtitles") that
"Check and remake" goes by, so they would never have been found. Now a job that makes the English from the speech
also makes again our unchanged translations that came from the video's English; the old file is removed only once
the new one is ready, so a job that fails keeps it. Edited files stay; a film whose speech can't be transcribed keeps
its set. Test: which languages are taken along, for each of those cases.

## Run 355: scenes during and after the credits
On the server, a 2026 superhero film lost 409 transcribed words "in the intro and credits". Its only marker (Intro
Skipper) was the credits: the last 9 minutes, which hold the mid- and post-credits scenes. Those were left out as if
they were a credits song. Now, inside the credits (not the intro), a run of at least 6 words heard surely (0.6+), not
sung and with no gap over 2 s is kept as dialogue; the song, stray words over the music and murmur the model isn't sure
of still go. The log line says how many were kept. Tests: a scene in the credits kept, the song, a few words and unsure
murmur dropped; an intro dropped whatever is said in it.

## Run 356: steering the speech model toward the cast's names
The user heard a character's name written as an ordinary word ("Reed" as "Breath"). The name fixing done afterwards
(run 107) goes by spelling, and leaves out names that are common words; neither catches that. Now Cohere Transcribe 2's
greedy decoding is steered toward the cast's names (NameBoost, contextual biasing as NeMo's boosting tree): the names'
spellings make a letter tree; at each step the pieces that start a name (at a word start) or go on with one begun get
a logit bonus before the best is picked. Names come from the roles (Names.ForBoost): each part of a role with a word
that isn't a common word ("Reed Richards", not "Invisible Woman"); common-word names get half the bonus. The
probabilities kept are the model's own. Set for every video (English speech, "Fix character names" on), so names never
carry over; the log says how many.
Measured (Cohere, benchmark clips, character names from Jellyfin's cast; names = official-subtitle words that are
cast names, found at the same place):
- 9 TV clips: names 110 → 115 of 142, recall 93.08 → 93.19%, precision 91.87 → 92.26%.
- Dune: Part Two: names 94 → 101 of 195; inside official lines precision 93.03 → 93.11%, recall 89.53 → 89.27% (23
  words lost, 14 won: greedy paths shift in a few sentences, most of them the invented "Lisan al-Gaib").
- Stronger bonuses (3, 4) gained 2 more names on TV but lost other words: 2 kept.
- First tried: any split of a name into pieces. On Dune it looped the decoder ("I'm going to the hospital." 50 times):
  "▁I" (for Irulan) and "▁H" (Harkonnen) got the bonus everywhere. Now a name begins only with the first piece of its
  shortest spelling, then any split goes on, and a name is never begun again with the piece just written.
Parakeet (the fallback on small servers) is not steered yet. Tests: the bonus tips a half-heard name but not a clear
word, splits, no bonus for "▁" alone, the loop guards, roles to names.

## Run 357: shot changes looked for while the speech is transcribed
On the server a 2.7-hour 1080p HEVC film spent 746 s finding shot changes after 385 s of transcription: ffmpeg decodes
every frame, one after the other with the speech. Now the cuts are looked for (ShotChangeReader.Background) from the
moment the transcription starts; the cues are timed to them once the words are in. Both share the CPU: on 10 minutes of
that film, 48 s of cuts and 30 s of speech one after the other finish in 58 s side by side; the whole job 74 → 54 s,
the same 241 cuts and 11 cues moved. Safeguards:
- Disposed at the end of the job, the search is stopped whenever it goes unused: the job failed or was cancelled,
  or the speech wasn't English and burned-in subtitles are read instead (stopped before the OCR starts).
- The transcription goes on when someone starts watching (only the ffmpeg steps yield); a search that yielded then
  is redone after the transcription, so the words are never thrown away for it, and the job yields only if they
  are still watching, as before.
- `-skip_frame noref` was tried: the same cuts but no faster (HEVC from x265 marks nearly all frames referenced).
Tests: the search stops when disposed and when the job is cancelled, the cuts found are kept, a failure isn't thrown
twice; end to end (ASUBZ_SHOTS_MEDIA) the cues are timed to cuts found alongside the speech.

## Run 358: Parakeet steered toward the names too; the bonus never outvotes "nothing" or "the end"
Parakeet (the speech model on servers under 8 GB) now gets the cast's names as Cohere does (run 356): the same
NameBoost, on its greedy TDT decoding, with its vocabulary's word starts read as "▁". First measured with the bonus
also against the blank ("nothing here"): names 83 → 95 of 195 on Dune: Part Two, but 600 words more and precision
86.3 → 78.2%: names written into music and the Chakobsa scenes. Now the bonus only picks between words
(ParakeetTdt.Steer): a blank stays a blank, and a name begun goes on across blank frames. Measured (int8 model):
- 9 TV clips: names 110 → 114 of 142, recall 91.35 → 91.30%, precision 93.31 → 93.27%.
- Dune: Part Two: names 83 → 91 of 195, recall 80.49 → 80.75%, precision 86.28 → 86.02%.
The same gap was in Cohere's steering: a bonus could beat the end of the text and write a name on. Now it picks only
between word pieces: TV the same (names 115 of 142, recall 93.19%, precision 92.26%); Dune names 101 of 195, precision
82.91 → 83.50% (above the 83.32% without steering), recall 89.25%.
Tests: Parakeet's blank is never outvoted, a name goes on across a blank frame, no names no change. The refactored
decoder gave the same words and times as the measured one on all 9 clips.

## Run 359: bug hunt in runs 356–358
- Role words that describe rather than name were names to steer toward and fix into: the 400 roles listed most on
  the server gave "Young" (from "Young Bill Randa") and "Narrator" (from "Narrator (voice)"). Now left out, with
  "Older", "Little", "Teen", "Host", "Announcer", "Voice", "Self" and the like, in both the steering and the name fixing
  (Names.Describing). Crew jobs ("Producer", "Screenplay") never got in: only actors' roles are read.
- Capitals: names that are common words (Will, Bill) get half the bonus on their capitalised piece, and the benchmark
  scores words without case, so a "will" → "Will" would not show. Checked against the outputs with and without
  steering: 23 of 12,850 words on the TV clips and 27 on Dune: Part Two changed only in case, none of them a cast
  name; they follow a sentence break that moved ("baggage" → "Baggage"). Nothing to fix.
- The transcriber is shared between videos: its names are set (or cleared) at the start of every transcription,
  before the language probe of untagged audio, and it has no other user. Fine.
- The shot-change search alongside the speech (run 357): every way out of the job was walked through (failed,
  cancelled, burned-in subtitles read instead, a foreign-language transcript, someone watching); each either uses the
  cuts or stops ffmpeg. Fine.

## Run 360: shouting and crying were marked as song lyrics
From the server's log: a handheld-camera horror film (English throughout, barely any music) had "15 lines marked as
song lyrics", all shouted or cried into the woods ("♪ Josh, where are you? ♪", "♪ I am so sorry. ♪"), minutes
apart: far-off voices score low on the VAD and draw their words out, as singing does. A song is sung phrases close
together, so now a phrase counts only with 3 of them (itself too) starting within 30 s (Lyrics.InSongs). Measured
offline on the same words and VAD (Cohere; words and VAD saved by the bench, ASUBZ_BENCH_VADDUMP):
- the film: 16 sung phrases → 0.
- 9 TV clips: the 11 phrases on official lyrics all stay; the others 21 → 12 (run 108 found some of those to be a song
  the official subtitles leave out). 2 in 30 s left 4 on the film, 3 in 45 s one more on TV.
The C# rule gives the same counts as the offline one. A sound-event model (CED, run 118) could tell music apart
better, but is a new download.

## Run 361: song lyrics: what the 30 s rule leaves, and a sound model measured (not built)
The superhero film of run 355 had 83 lines marked as lyrics; about 15 are songs (the opening song, one played twice,
the end-credits song). The rest is a villain speaking slowly over the score, in clusters, which run 360's rule keeps.
Its sung phrases (113): 8 in the four songs, 105 elsewhere; with the rule 5 and 67 (three lone song lines lost).
Tried without a model: seconds per letter, VAD, word confidence and a pitch-steadiness measure (held notes) overlap
between lyrics and the rest. CED, the AudioSet classifier of run 118 (features rebuilt in numpy and checked on its
test sounds), scoring "singing" (any singing class, vocal music, a cappella) over 10 s from 2 s before each phrase:
- tiny (6 MB), a phrase kept at 0.01 or more: official lyrics on the nine clips 11 of 11 kept (the other phrases 21
  → 11, some songs the subtitles leave out); the horror film 16 → 1; the superhero film 8 of 8 song phrases kept,
  the rest 105 → 28. About 0.1 s a phrase on the CPU.
- base (87 MB): the same but the horror film 0, not worth 14 times the download.
Over the phrase alone (1 s at least) it didn't separate: the surrounding music is what it hears.
Not built: it is a new model download, which waits for the user's go-ahead.

## Run 362: song lyrics are no longer marked
The user's decision after run 361: lyrics are left alone. The "♪ … ♪" marking of sung lines and its setting ("Mark
song lyrics") are gone: too often a slow line over a score (105 phrases in the superhero film) or shouting (16 in the
horror film) was taken for singing, and a wrong ♪ tells the viewer a line is a song. Sung lines are now plain
subtitles, as the words were heard. What stays: the sung stretches are still found (Lyrics.Sung, with run 360's
3-in-30 s rule), only to leave the songs over the credits out (run 355), and ♪ marks in a text that is read (a
video's English subtitles) are still translated as before. The sound model of run 361 is not built. Subtitles made
before keep their marks until they are made again.

## Run 363: song lyrics are left out, except in musicals
The user's wish, clarified after run 362: songs in films and series that aren't musicals should get no subtitles
at all. Leaving a line out is worse than marking it when it is wrong (it deletes dialogue), and run 361 showed the
VAD-and-word-length test alone takes a villain speaking over the score for singing. Now each phrase that sounds sung
(Lyrics.Phrases) is checked by CED tiny (SongCheck; 6 MB from sherpa-onnx's Hugging Face repository, pinned by
revision and SHA-256, downloaded with the first transcription): its singing classes over 10 s from 2 s before the
phrase, 0.03 or more. Those phrases' words are left out before the cues are built, so every language is without
them. Musicals keep their songs (Jellyfin genre Musical or Music, the video's or its series'). No sound model (a
failed download, a broken file): nothing is left out. The confirmed phrases also decide the songs over the
credits (run 355); without the model the 3-in-30 s rule still does. Setting "Leave out song lyrics" (on).
Measured through the plugin's own code on the same transcripts (the features match the numpy reference within
0.01 dB; a cappella 0.731 as there):
- the superhero film: 35 of its 113 sung-sounding phrases left out, all sung (the opening song, a song played twice,
  the one over the credits, "The End of the World" after them); none of the villain's lines.
- the horror film: 0 of 16 (all shouting).
- the nine clips: 19 of 32, the songs of Rick and Morty, Slow Horses and Landman; none in the others.
- end to end on the film's first 10 minutes: the model downloaded and checked, 15 sung words left out (4 phrases,
  the opening song), 0.1 s to load.
The built-in engine only (the GPU engine keeps lyrics).

## Run 364: lyric removal, reviewed; ♪ lines of read text left out too
Walked through run 363's paths: a musical fetches no sound model and keeps all; a failed download or a broken model
leaves every line; the confirmed phrases feed the credits-song step, the 3-in-30 s rule only without the model.
One fault: with the sung words gone, their stretch was "speech without words" to the burned-in reader
(BurnedIn.Wordless), which would have read the picture over each song for nothing. The songs left out are now
among the stretches it skips.
Also: subtitles made from text rather than speech (a foreign film's English subtitles, burned-in ones, a forced
track's lines) kept their lyrics. There the marks are certain: lines marked ♪, ♫ or "# " (a dialogue dash before
them or not) are left out, unless the video is a musical (Lyrics.WithoutMarked); a cue left empty goes, one left
with one dashed line loses its dash. "We're #1 fans" stays. The log says how many.

## Run 365: the settings page after the lyrics changes; a video of nothing but songs
- Settings page: the page tests (every saved setting exists, every element the script uses is on the page) pass
  with "Leave out song lyrics"; "Mark song lyrics" is gone from the page and the configuration.
- A concert or music video not tagged Musical or Music could lose every line. An empty file is never written and
  was recorded as a failure, so the whole video would have been transcribed again on every run. Now it is skipped
  ("nothing but singing", remembered until the file changes), unless a forced track gives it lines; the same for a
  text source that is nothing but ♪ lines.
- Near the end of the audio the sound model's 10 s window was cut short and heard less of the music; it now slides
  back to stay 10 s (no phrase of the benchmark sets lies there, so their measurements stand).
- Measured end to end on a film's opening song (14 s): the two lines the VAD hears as singing are left out, a musical
  keeps them. The last line, sung as clearly as speech, is not a candidate (VAD 0.29 over the 0.2 gate) and stays.
  The gate stays: it keeps dialogue spoken over a song from ever reaching the sound model, which hears the music
  around it.
