# Asubz

Jellyfin plugin + GPU engine that writes English, Swedish and Spanish subtitles from the audio of movies and TV shows.
English is transcribed first (Parakeet + Whisper ensemble with dialogue separation); Swedish and Spanish are translated
from the English. Design, decisions and benchmark numbers: [DESIGN.md](DESIGN.md).

## Requirements
- Jellyfin **12.x** (the plugin is built against the 12.0 API, `targetAbi` 12.0.0.0).
- An engine machine with an NVIDIA GPU (12 GB tested: RTX 3060), Python 3.13, ffmpeg on PATH, ~10 GB disk.

## 1. Engine
```powershell
cd engine
.\setup.ps1
.\start-engine.ps1                                        # local only, http://127.0.0.1:8765
.\start-engine.ps1 -BindHost 0.0.0.0 -ApiKey <secret>     # if Jellyfin runs on another machine
```
Check: open `http://<engine>:8765/v1/health`. The first job downloads the models (~6 GB).
The engine runs one job at a time; a 12-minute film takes ~1.5–2 min on an RTX 3060.

## 2. Plugin
Install it from the Asubz plugin repository (recommended — Jellyfin then also offers updates):
1. Dashboard → Plugins → **Repositories** (manage repositories) → add
   - Name: `Asubz`
   - URL: `https://raw.githubusercontent.com/Capish85/asubz/main/manifest.json`
2. Plugins → **Catalog** → Asubz → Install, then restart Jellyfin.
3. Plugins → Asubz: set **Engine URL** (and API key), press **Test connection**.
4. Dashboard → Scheduled Tasks → **Generate subtitles (Asubz)** → run it once for the existing library
   (add a schedule if you want). New items are processed automatically unless you turn that off.

Manual install instead: download `asubz_<version>.zip` from the GitHub Releases page and unzip it into
`<jellyfin data>/plugins/Asubz_<version>/`, then restart Jellyfin.

Output: `Movie.en.asubz.srt`, `Movie.sv.asubz.srt`, `Movie.es.asubz.srt` next to the video; Jellyfin shows them as
"English - asubz" etc. Existing subtitle files are never overwritten; languages that already have a (non-forced)
subtitle are skipped. Items that fail 3 times are listed on the plugin page and skipped until the file changes.

## Build / test
```powershell
cd plugin\Asubz.Plugin; dotnet build -c Release                       # against Jellyfin 12.0 API
dotnet build -c Release -p:JellyfinVersion=12.4.0                      # check against a newer 12.x
cd ..\Asubz.Plugin.Tests; dotnet test                                  # unit + wiring tests
# with a running engine: also the full item round trip
$env:ASUBZ_ENGINE_URL='http://127.0.0.1:8765'; $env:ASUBZ_TEST_MEDIA='..\..\engine\testdata\sample.mkv'; dotnet test
```

## Releasing a new version
```powershell
git tag -a v0.4.0.0 -m "What changed (shown as the changelog in Jellyfin)"
git push origin v0.4.0.0
```
The *Release plugin* workflow tests and builds the plugin, publishes `asubz_0.4.0.0.zip` as a GitHub release and adds
the version (with its MD5 checksum) to `manifest.json` on `main`. Jellyfin servers pick it up on their next repository refresh.

## Known limits
- Single video files only: DVD/Blu-ray folders, ISO images and multi-part films are skipped.
- Speech in very loud scenes is still missed (~86% word recall at -3 dB SNR in our benchmark).
- Swedish/Spanish-language audio (Whisper translate → English) is implemented but not benchmarked yet.
- Not yet run inside a live Jellyfin server.
