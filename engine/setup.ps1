# Creates engine\.venv and installs the pinned engine dependencies (~4 GB incl. PyTorch CUDA).
# Models (~6 GB: Whisper large-v3, Parakeet v2, NLLB-200 1.3B, Demucs) download on first use.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Test-Path .venv)) { python -m venv .venv }
.\.venv\Scripts\python.exe -m pip install --upgrade pip
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
.\.venv\Scripts\python.exe -c "import torch; print('CUDA available:', torch.cuda.is_available())"
