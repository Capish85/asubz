# Asubz

Jellyfin plugin that writes subtitles from the audio of movies and TV shows, entirely inside Jellyfin: install it from
the plugin catalog and it works, no other software needed.

- **Built in (default):** English subtitles transcribed on the server's CPU with NVIDIA Parakeet-TDT 0.6B, then
  translated to Swedish and Spanish with Helsinki-NLP Opus-MT (all ONNX); Norwegian, Danish, Finnish, German, French,
  Dutch and Italian can be added under "More languages". Transcription runs about 45× faster than real
  time on 8 threads (roughly 3 minutes for a 2-hour film); each translation adds about a minute or two.
  The speech model is chosen automatically (Engine tab): on a server with 8 GB of memory or more it is Cohere Transcribe
  2 Nano, which finds more of the dialogue, above all quiet, mumbled or shouted lines (95% of the official subtitles'
  words on our test episodes against 94%), at about twice the transcription time (35 s against 18 s for 12 minutes of audio on a 6-core CPU), ~1 GB more memory and 2.7 GB on disk; otherwise,
  and for a video when memory or disk space is short at the time, Parakeet. Either can also be picked by hand.
- **One set, from one English:** every video gets Asubz's own subtitles in each chosen language, whatever subtitles it
  already has. The translations are made from Asubz's own English, so all its files for a video say the same thing;
  the video's other subtitles stay, to switch to in the player. A file of someone else's where Asubz would write
  (only when the `.asubz` tag is off) is never overwritten, and that language is left.
- **Invented and foreign languages:** where the speech isn't English (Dune's Chakobsa, the French scenes of a Mission:
  Impossible), the subtitles take the lines from the release's forced English subtitles (the English file too) or, when
  the film shows them only in the picture, read them from the video with PaddleOCR (a 10 MB download; translations
  only, since the English is on screen already). The speech model's guesses at
  those lines are left out. On Dune: Part Two this found 133 lines that its English subtitle file doesn't have.
- **Foreign films with English subtitles:** a film whose speech the built-in engine can't transcribe gets its set from
  its own English subtitles (the English file too, cleaned and timed).
- **Foreign films with English burned in:** a film whose speech isn't English is checked for English subtitles in
  the picture (40 frames, about 10 s); when it has them, the whole film is read (about 4 min per hour) and translated.
- **Intros and credits:** with Jellyfin's intro/credits markers (from an intro detection plugin), theme and credits
  songs are left out of the transcript and rolling credits are never read as subtitles.
- **Character names:** names the speech model mishears ("Ejamis", "Stogar") are corrected to the character names in
  Jellyfin's cast list. Translations keep names as they are.
- **No song lyrics:** songs get no subtitles, except in musicals (genre Musical or Music). A small sound model (6 MB)
  makes sure it is singing before a line is left out (built-in engine).
- **Speaker dashes:** a subtitle holding two sentences said by different voices gets a dash before each, where a
  small voice model is sure (about half of such lines; built-in engine).
- **Shot changes:** transcribed subtitles end on nearby cuts in the picture, as subtitlers time them.
- **Subtitles from elsewhere:** when a foreign film's English subtitles are the source, they are checked against the speech;
  early, late or wrong-frame-rate ones are corrected in the translations, and, if you tick the box, in the .srt itself
  (the file as it was is kept as name.srt.asubz-original). Lines in italics (narration, voices off screen) and lines
  placed at the top of the picture stay so in the translations (with the GPU engine, from its version of 2026-12-26
  on); files in UTF-8, UTF-16 or the older Windows-1252 are all read.
- **Quality list:** the plugin page lists how sure the speech model was per video, least sure first.
- **Image subtitles:** such a film whose only English subtitles are Blu-ray images (PGS) gets its set from those,
  read with the same text reader (Dune, 2021: 99.4% of the words of its text track, every line at the same time).
- **Optional GPU engine:** a separate Python service with a Parakeet + Whisper ensemble, dialogue separation and the
  larger NLLB translation model. It also handles films whose dialogue isn't English.

Design, decisions and benchmark numbers: [DESIGN.md](DESIGN.md).

## Requirements
- Jellyfin **12.x** (built against the 12.0 API, `targetAbi` 12.0.0.0) on Linux x64/arm64, Windows x64 or macOS arm64
  (Jellyfin's official Docker images included).
- Free disk for the models: about 1 GB with Parakeet, 3 GB with Cohere (the automatic choice with 8 GB of memory or more); RAM while a film is transcribed: about 1.5 GB with Parakeet, 2.5 GB with Cohere.

## Install
1. Dashboard → Plugins → **Repositories** (manage repositories) → add
   - Name: `Asubz`
   - URL: `https://raw.githubusercontent.com/Capish85/asubz/main/manifest.json`
2. Plugins → **Catalog** → Asubz → Install, then restart Jellyfin.
3. Dashboard → Scheduled Tasks → **Generate subtitles (Asubz)**: it runs every night at 02:00 (the schedule can be
   changed there); start it once to begin with the existing library now. New items are processed automatically unless
   you turn that off.
   The task works newest additions first, a season episode by episode.
   At start-up Asubz keeps its plugin folder small: it removes the ONNX Runtime builds for other platforms (about
   100 MB) and older Asubz version folders Jellyfin couldn't delete when updating on Windows.

The settings page is in the dashboard's side menu under the plugins section (**Asubz**), as well as under Plugins.
Its Overview shows what Asubz is doing now and has buttons to run the nightly task, pause or resume background
work (kept over a restart; "Generate now" still works) and open the log. Generate finds a movie, episode, season or
show and makes or remakes its subtitles; Maintenance lists failed videos (retry one now) and the transcription quality
(make one again).
Asubz also keeps its own log, `asubz.log` in Jellyfin's log folder (rolling, 5 MB × 3 by default), viewable under
Maintenance → Log.

The first run downloads the models (from Hugging Face, checksum-verified) into the plugin's data folder: the speech
model is about 650 MB (Cohere Transcribe 2 Nano: 910 MB, from Cohere's own repository, plus 1.8 GB of full-precision
weights the plugin builds from it once) and each translation model about 110 MB (only the languages you enable are fetched; the download
stops at once with a message when the disk is too full). The plugin page shows whether they are downloaded and how
many CPU threads are used (default: half the cores, so transcoding keeps its share; changeable there).
All of Asubz's work (ffmpeg's audio extraction, speech recognition, translation) runs below normal priority, so
playback and transcoding always get the CPU first. The models stay loaded between the videos of a batch and are
released (with their memory, about 1.5 GB) after 2 minutes without work.

Manual install instead: download `asubz_<version>.zip` from the GitHub Releases page and unzip it into
`<jellyfin data>/plugins/Asubz_<version>/`, then restart Jellyfin.

**An update that doesn't take** (Jellyfin keeps showing the old version, or the new one disappears after the restart):
restart the Jellyfin *service* after an update, not only the server from the dashboard. A dashboard restart keeps the
old version's files locked, so Jellyfin can't remove the old version folder, and on Jellyfin 12.4 a half-removed old
folder (no `meta.json`) can win over the new version, which Jellyfin then deletes. Since 0.6.3.0 Asubz repairs such
folders at start-up so the next update loads. Versions before that can't, so if an update into 0.6.3.0 doesn't take:
stop the Jellyfin service, delete every `Asubz_<version>` folder in `<jellyfin data>/plugins/` (keep the `Asubz.Plugin`
folder: models, settings and the list of made subtitles are there), unzip the release into `Asubz_<version>/` as above,
and start the service.

Output: `Movie.en.asubz.srt`, `Movie.sv.asubz.srt` and `Movie.es.asubz.srt` next to the video (or in Jellyfin's
metadata folder for the item when the media folder is read-only); Jellyfin shows them as "English - asubz" and so on.
- Existing subtitle files are never overwritten; languages that already have a (non-forced) subtitle are skipped.
- When a video is replaced by a different release (e.g. a Radarr/Sonarr upgrade, also under the same file name), its
  Asubz subtitles are replaced too. Subtitles whose video was removed are cleaned up (not while the share is offline).
  Files you edited by hand are never touched.
- A subtitle you delete is not generated again ("Allow regenerating deleted subtitles" on the plugin page undoes that).
- Every version of a movie (e.g. 1080p and 4K files) gets its own subtitles.
- New items are processed automatically, but when a whole library is added at once (more than 20 items within
  30 minutes) the rest is left for the scheduled task, so the server isn't busy for days unannounced.
- Items that fail 3 times are listed on the plugin page and skipped until the file changes.
- Background work stays out of the way: before each item it waits while someone is watching a video (on by default), and
  optionally only starts items within set hours (e.g. 01-07).
- **Make again** on the plugin page: search a movie, episode, season or whole show and have its subtitles made again
  (the first video right away, the rest when nobody is watching and within the allowed hours), for example after
  switching speech model. Asubz deletes only the files it made itself in the languages it
  makes now; files someone edited and subtitles from elsewhere are kept. If the separate engine doesn't answer, nothing
  is deleted.
- **Generate now** on the plugin page: search a movie or episode and make its subtitles right away, without waiting
  for the schedule, playback or the allowed hours (also retries an item that failed 3 times). The same from a video's own
  page: **⋯ → Edit subtitles → Search**, then "Make … subtitles with Asubz" (Jellyfin logs this as a subtitle that
  could not be handed over at once, which is how the work is queued without touching any Jellyfin file).

## Optional: GPU engine (every spoken language, best accuracy)
On a machine with an NVIDIA GPU (12 GB tested: RTX 3060), Python 3.13 and ffmpeg:
```powershell
cd engine
.\setup.ps1
.\start-engine.ps1 -BindHost 0.0.0.0 -ApiKey <secret>
```
Then on the plugin page tick **Use a separate Asubz engine**, set the Engine URL (`http://<gpu-machine>:8765`) and the
same API key, and press **Check engine**. The first job downloads its models (~6 GB).
An engine older than 0.6 makes only Swedish and Spanish: languages picked under "More languages" are then left out
(and asked for again every 6 hours) until it is updated; Swedish and Spanish are still made.

## Build / test
```powershell
cd plugin\Asubz.Plugin; dotnet build -c Release                       # against Jellyfin 12.0 API
dotnet build -c Release -p:JellyfinVersion=12.4.0                      # check against a newer 12.x
cd ..\Asubz.Plugin.Tests; dotnet test                                  # unit, wiring, ONNX Runtime load
# built-in engine end to end (model folder from Hugging Face, sample film with an English audio track)
$env:ASUBZ_PARAKEET_DIR='<parakeet-tdt-0.6b-v2-onnx folder>'; $env:ASUBZ_TEST_MEDIA='..\..\engine\testdata\sample.mkv'; dotnet test
# with a running GPU engine: the remote round trip
$env:ASUBZ_ENGINE_URL='http://127.0.0.1:8765'; dotnet test
# Python: release scripts and the engine (no GPU or models needed); from the repository root
python -m pytest -q scripts/tests engine/tests
```
Tests that need models, a running engine or ffmpeg are reported as Skipped (with the variables to set) when those
are missing; set `ASUBZ_REQUIRE_FFMPEG=1` (as CI does) to make a missing ffmpeg fail instead.
`scripts/package_plugin.py` builds the release zip (plugin, ONNX Runtime for each platform, meta.json, notices).

## Releasing a new version
```powershell
git tag -a v0.5.0.0 -m "What changed (shown as the changelog in Jellyfin)"
git push origin v0.5.0.0
```
The *Release plugin* workflow tests and builds the plugin, publishes `asubz_0.5.0.0.zip` as a GitHub release and adds
the version (with its MD5 checksum) to `manifest.json` on `main`. Jellyfin servers pick it up on their next repository refresh.

## Known limits
- The built-in engine transcribes English, and (setting on by default) Swedish, Danish, Finnish, German, French,
  Spanish, Italian, Dutch, Polish, Russian, Ukrainian, Czech, Hungarian and Estonian with NVIDIA Parakeet v3, translated
  to English and from there to the other languages; rougher than English (78% of the words of a Swedish reality show).
  It prefers an English audio track; audio tagged with another language (Japanese, Korean...) or with no speech is
  skipped and listed on the plugin page, unless the video has English subtitles (in the file, beside it or burned in) to
  translate. Untagged audio is taken as English unless the release name says otherwise (`Show.S01.SWEDiSH.WEB-DL...`)
  or the speech plainly isn't (with Cohere, a 3-minute sample first: untagged Japanese anime is skipped in seconds);
  audio tagged with another language whose speech turns out to be English is handled as English (the log says so).
  The GPU engine handles every language.
- Single video files only: DVD/Blu-ray folders, ISO images, `.strm` links and multi-part films are skipped.
- The built-in engine needs about 1.3 GB of free memory (2.6 GB with Cohere Transcribe 2 Nano); with less it doesn't start (the run stops with a message on the
  dashboard) rather than risk Jellyfin being killed.
- Speech in very loud scenes is still missed (built-in: 96% word recall at 10 dB SNR, 79% at -3 dB in our benchmark).
- Not yet run inside a live Jellyfin server.

Third-party components and licenses: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
