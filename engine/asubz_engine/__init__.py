import os, sys
from pathlib import Path

def _add_cuda_dlls():
    """pip-installed CUDA libs (nvidia-*-cu12) live in site-packages; make them loadable on Windows."""
    if sys.platform != "win32":
        return
    import site
    for base in site.getsitepackages():
        for p in (Path(base) / "nvidia").glob("*/bin"):
            os.add_dll_directory(str(p)); os.environ["PATH"] = f"{p};{os.environ['PATH']}"
_add_cuda_dlls()
