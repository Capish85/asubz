# Third-party components

## Shipped in the plugin zip

- **ONNX Runtime** (Microsoft.ML.OnnxRuntime, managed and native libraries). MIT License, Copyright (c) Microsoft Corporation.
  https://github.com/microsoft/onnxruntime
- **Microsoft.ML.Tokenizers** (SentencePiece tokenizer) and **System.Numerics.Tensors**. MIT License,
  Copyright (c) .NET Foundation and Contributors. https://github.com/dotnet/machinelearning, https://github.com/dotnet/runtime
- **Silero VAD v6** (`silero_vad_v6.onnx`, the batched export bundled with faster-whisper). MIT License,
  Copyright (c) 2020-present Silero Team; export Copyright (c) 2023 SYSTRAN. https://github.com/snakers4/silero-vad,
  https://github.com/SYSTRAN/faster-whisper
- **NeMo log-mel preprocessor** (`nemo128.onnx`) and the TDT greedy decoding logic, ported from onnx-asr. MIT License,
  Copyright (c) 2025 Ilya Stupakov. https://github.com/istupakov/onnx-asr

## Downloaded on first use (not redistributed)

- **NVIDIA Parakeet-TDT 0.6B v2**, ONNX int8 export `istupakov/parakeet-tdt-0.6b-v2-onnx` (pinned revision).
  Licensed CC-BY-4.0 by NVIDIA. https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2
- **Helsinki-NLP Opus-MT en-sv and en-es**, ONNX int8 exports `Xenova/opus-mt-en-sv` and `Xenova/opus-mt-en-es`
  (pinned revisions). Apache License 2.0, Language Technology Research Group at the University of Helsinki.
  https://huggingface.co/Helsinki-NLP/opus-mt-en-sv, https://huggingface.co/Helsinki-NLP/opus-mt-en-es
- **Cohere Transcribe 2 Nano** (optional speech model), `CohereLabs/cohere-transcribe-2.0-nano` (pinned revision),
  Apache License 2.0, Cohere. The plugin downloads the official files; it ships ONNX graphs exported from the model
  (with 1.4 MB of its weights, modified: folded into the graph by the export) and rebuilds the rest of the weights from
  the official file. https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano
- **PaddleOCR PP-OCRv3 mobile text detector and PP-OCRv5 English recogniser** (reads subtitles burned into the
  picture), ONNX export `monkt/paddleocr-onnx` (pinned revision). Apache License 2.0, PaddlePaddle authors.
  https://github.com/PaddlePaddle/PaddleOCR

The license texts of everything shipped (and the notices of their own third-party code) are in the `licenses/`
folder, in the repository and in the plugin zip. The models' licenses are at the linked pages.

## Word list (plugin/Asubz.Plugin/Local/Assets/words.txt.gz)

The 32,333 whole words of the Helsinki-NLP Opus-MT en-sv vocabulary (Xenova/opus-mt-en-sv, revision
33d522d806c041cdebecd549c558d22a2b9b4ea4), Apache-2.0, used to tell common words from character names.
