# Third-party components

## Shipped in the plugin zip

- **ONNX Runtime** (Microsoft.ML.OnnxRuntime, managed and native libraries). MIT License, Copyright (c) Microsoft Corporation.
  https://github.com/microsoft/onnxruntime
- **Silero VAD v6** (`silero_vad_v6.onnx`, the batched export bundled with faster-whisper). MIT License,
  Copyright (c) 2020-present Silero Team; export Copyright (c) 2023 SYSTRAN. https://github.com/snakers4/silero-vad,
  https://github.com/SYSTRAN/faster-whisper
- **NeMo log-mel preprocessor** (`nemo128.onnx`) and the TDT greedy decoding logic, ported from onnx-asr. MIT License,
  Copyright (c) 2025 Ilya Stupakov. https://github.com/istupakov/onnx-asr

## Downloaded on first use (not redistributed)

- **NVIDIA Parakeet-TDT 0.6B v2**, ONNX int8 export `istupakov/parakeet-tdt-0.6b-v2-onnx` (pinned revision).
  Licensed CC-BY-4.0 by NVIDIA. https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2

Full license texts are available at the linked repositories.
