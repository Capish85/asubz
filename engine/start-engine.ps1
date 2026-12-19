# Starts the Asubz engine HTTP API.
#   -BindHost 0.0.0.0 to accept the Jellyfin server from another machine (then set -ApiKey and the same key in the plugin).
param(
    [string]$BindHost = '127.0.0.1',
    [int]$Port = 8765,
    [string]$ApiKey = $env:ASUBZ_API_KEY,
    [string]$WorkDir = $env:ASUBZ_WORKDIR
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if ($BindHost -ne '127.0.0.1' -and -not $ApiKey) {
    Write-Warning 'Listening on the network without an API key: anyone on the LAN can submit jobs. Pass -ApiKey.'
}
if ($ApiKey) { $env:ASUBZ_API_KEY = $ApiKey }
if ($WorkDir) { $env:ASUBZ_WORKDIR = $WorkDir }
.\.venv\Scripts\python.exe -I -m uvicorn asubz_engine.server:app --app-dir $PSScriptRoot --host $BindHost --port $Port
