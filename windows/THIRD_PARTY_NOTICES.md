# Third-party notices (Windows)

Cadabra for Windows bundles the following third-party components.

## SenseVoice-Small speech recognition model

- Model: SenseVoice-Small (`sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17`, int8), converted to ONNX by the sherpa-onnx project
- Authors: FunAudioLLM / Tongyi Lab, Alibaba Group — https://github.com/FunAudioLLM/SenseVoice
- License: FunASR Model Open Source License Agreement, version 1.1 — https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE
  (the model's own LICENSE file is next to it, in `model\LICENSE`)

## ONNX Runtime

- https://github.com/microsoft/onnxruntime (the Microsoft.ML.OnnxRuntime NuGet package)
- License: MIT

## llama.cpp and ggml

- https://github.com/ggml-org/llama.cpp, Windows release b12977 (Vulkan build), used for the optional correction
- License: MIT (the release's LICENSE files are next to its libraries); the OpenMP runtime it ships (`libomp.dll`)
  is under the Apache License 2.0 with LLVM Exceptions
- The correction model itself (Qwen4, Qwen3.6 or Qwen3.5, Apache License 2.0) is not bundled; it is downloaded on request from Hugging Face.

## Microsoft Visual C++ runtime

- `vcruntime140*.dll`, `msvcp140*.dll` and the other files of the Visual C++ Redistributable (x64), which
  ONNX Runtime and llama.cpp need; next to the program so that it runs on a Windows without the runtime installed.
- Microsoft Visual C++ Redistributable, distributed under the Visual Studio license terms for redistributable code.

## Word list

- `words.txt.gz`: Webster's Second International word list (`web2`, as shipped with BSD and macOS), in the public domain.

## Pinyin table

- `pinyin.txt`: the Mandarin reading of each Chinese character as given by the Unicode CLDR / ICU Han-Latin
  transliteration. Unicode License v3 — https://www.unicode.org/license.txt
