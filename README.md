# Asubz

Jellyfin plugin that writes subtitles from the audio of movies and TV shows, entirely inside Jellyfin: install it from
the plugin catalog and it works, no other software needed.

- **Built in (default):** English subtitles, transcribed on the server's CPU with NVIDIA Parakeet-TDT 0.6B (ONNX).
  About 40× faster than real time on 8 threads, so a 2-hour film takes roughly 3 minutes on a modern CPU.
- **Optional GPU engine:** a separate Python service that adds a Parakeet + Whisper ensemble with dialogue separation
  and Swedish/Spanish translation. Swedish and Spanish currently need it.

Design, decisions and benchmark numbers: [DESIGN.md](DESIGN.md).

## Requirements
- Jellyfin **12.x** (built against the 12.0 API, `targetAbi` 12.0.0.0) on Linux x64/arm64, Windows x64 or macOS arm64
  (Jellyfin's official Docker images included).
- About 1 GB of free disk for the speech model and 1.5 GB of RAM while a film is transcribed.

## Install
1. Dashboard → Plugins → **Repositories** (manage repositories) → add
   - Name: `Asubz`
   - URL: `https://raw.githubusercontent.com/Capish85/asubz/main/manifest.json`
2. Plugins → **Catalog** → Asubz → Install, then restart Jellyfin.
3. Dashboard → Scheduled Tasks → **Generate subtitles (Asubz)** → run it once for the existing library
   (add a schedule if you want). New items are processed automatically unless you turn that off.

The first run downloads the speech model (about 650 MB, from Hugging Face, checksum-verified) into the plugin's data
folder. The plugin page shows whether it is downloaded and how many CPU threads are used (default: half the cores, so
transcoding keeps its share; changeable there).

Manual install instead: download `asubz_<version>.zip` from the GitHub Releases page and unzip it into
`<jellyfin data>/plugins/Asubz_<version>/`, then restart Jellyfin.

Output: `Movie.en.asubz.srt` (and `.sv` / `.es` with the GPU engine) next to the video; Jellyfin shows it as
"English - asubz". Existing subtitle files are never overwritten; languages that already have a (non-forced) subtitle
are skipped. Items that fail 3 times are listed on the plugin page and skipped until the file changes.

## Optional: GPU engine (Swedish, Spanish, best accuracy)
On a machine with an NVIDIA GPU (12 GB tested: RTX 3060), Python 3.13 and ffmpeg:
```powershell
cd engine
.\setup.ps1
.\start-engine.ps1 -BindHost 0.0.0.0 -ApiKey <secret>
```
Then on the plugin page tick **Use a separate Asubz engine**, set the Engine URL (`http://<gpu-machine>:8765`) and the
same API key, and press **Check engine**. The first job downloads its models (~6 GB).

## Build / test
```powershell
cd plugin\Asubz.Plugin; dotnet build -c Release                       # against Jellyfin 12.0 API
dotnet build -c Release -p:JellyfinVersion=12.4.0                      # check against a newer 12.x
cd ..\Asubz.Plugin.Tests; dotnet test                                  # unit, wiring, ONNX Runtime load
# built-in engine end to end (model folder from Hugging Face, sample film with an English audio track)
$env:ASUBZ_PARAKEET_DIR='<parakeet-tdt-0.6b-v2-onnx folder>'; $env:ASUBZ_TEST_MEDIA='..\..\engine\testdata\sample.mkv'; dotnet test
# with a running GPU engine: the remote round trip
$env:ASUBZ_ENGINE_URL='http://127.0.0.1:8765'; dotnet test
```
`scripts/package_plugin.py` builds the release zip (plugin, ONNX Runtime for each platform, meta.json, notices).

## Releasing a new version
```powershell
git tag -a v0.5.0.0 -m "What changed (shown as the changelog in Jellyfin)"
git push origin v0.5.0.0
```
The *Release plugin* workflow tests and builds the plugin, publishes `asubz_0.5.0.0.zip` as a GitHub release and adds
the version (with its MD5 checksum) to `manifest.json` on `main`. Jellyfin servers pick it up on their next repository refresh.

## Known limits
- The built-in engine writes English only; Swedish/Spanish translation inside the plugin is the next step.
- The built-in engine expects English dialogue; films in other languages need the GPU engine.
- Single video files only: DVD/Blu-ray folders, ISO images and multi-part films are skipped.
- Speech in very loud scenes is still missed (built-in: 96% word recall at 10 dB SNR, 79% at -3 dB in our benchmark).
- Not yet run inside a live Jellyfin server.

Third-party components and licenses: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
