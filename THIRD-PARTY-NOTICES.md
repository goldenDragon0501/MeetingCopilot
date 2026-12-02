# Third-party components

AIVoice Copilot is MIT-licensed, and every component it ships or downloads by default is open source or openly
licensed. Speech recognition and answer generation run on your computer by default. Two optional cloud providers
(Deepgram Flux for speech, and any OpenAI-compatible cloud API for complex questions) are proprietary services.
Both are off by default, and you need your own account to use them.

## Code shipped with the app

| Component | Used for | License |
|---|---|---|
| [.NET runtime and WPF](https://github.com/dotnet) | Application runtime and user interface | MIT |
| [NAudio](https://github.com/naudio/NAudio) (NAudio.Wasapi) | Audio capture (WASAPI) | MIT |
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (org.k2fsa.sherpa.onnx) | True streaming speech recognition | Apache 2.0 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) (bundled with sherpa-onnx) | Neural network inference for sherpa-onnx | MIT |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | .NET bindings for whisper.cpp | MIT |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and [ggml](https://github.com/ggml-org/ggml) | Speech recognition fallback | MIT |
| [SharpZipLib](https://github.com/icsharpcode/SharpZipLib) | Unpacking downloaded speech models (.tar.bz2) | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | Optional local session storage | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | SQLite native bindings | Apache 2.0 |
| [SQLite](https://sqlite.org) | Embedded database | Public domain |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) server (bundled in `engine\`) | Local language-model inference | MIT |
| LLVM OpenMP runtime (`libomp.dll`, bundled with llama.cpp) | Multi-threading for llama.cpp | Apache 2.0 with LLVM exception |

## Open models (downloaded on first use)

| Model | Used for | License |
|---|---|---|
| [Zipformer streaming English](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26) (k2-fsa, sherpa-onnx release) | Streaming speech recognition, English | Apache 2.0 |
| [NVIDIA Nemotron 3.5 ASR streaming 0.6B](https://huggingface.co/nvidia/nemotron-3.5-asr-streaming-0.6b) (sherpa-onnx int8 conversion) | Streaming speech recognition, multilingual (English, Spanish, Portuguese and more) | OpenMDW 1.1 |
| [OpenAI Whisper](https://github.com/openai/whisper) tiny / base / small (ggml conversions by whisper.cpp) | Speech recognition fallback | MIT |
| [Qwen2.5 0.5B / 1.5B Instruct](https://huggingface.co/Qwen) (official GGUF) | Live drafts and answers | Apache 2.0 |
| [Qwen3 1.7B](https://huggingface.co/Qwen/Qwen3-1.7B) (Q4_K_M GGUF by Unsloth, optional) | Live drafts and answers | Apache 2.0 |
| [Qwen3 4B](https://huggingface.co/Qwen/Qwen3-4B-GGUF) (official GGUF, optional) | Complex questions and F9 | Apache 2.0 |

Download locations are pinned in `src/AIVoiceCopilot.Core/AI/ModelCatalog.cs`. You can also place any other GGUF
file, Whisper ggml file or sherpa-onnx streaming transducer folder in `%LOCALAPPDATA%\AIVoiceCopilot\models`, and
select it in Settings.

## Optional proprietary services (off by default)

| Service | Used for | Terms |
|---|---|---|
| [Deepgram Flux](https://developers.deepgram.com/docs/flux/quickstart) | Cloud streaming speech recognition with turn detection | Deepgram terms; your own API key; audio is sent to Deepgram |
| Any OpenAI-compatible cloud API (OpenAI, Groq, OpenRouter, Together…) | Complex questions and F9 | That provider's terms; your own API key; the customer's words for those requests are sent to it |

## Development, benchmark and test tools (not shipped)

| Component | License |
|---|---|
| xUnit | Apache 2.0 |
| Microsoft.NET.Test.Sdk | MIT |
| coverlet | MIT |
| [Concentus](https://github.com/lostromb/concentus) and Concentus.Oggfile (Opus decoding for benchmark audio) | BSD 3-Clause |
| [PureFlac](https://github.com/FatJohn/PureFlac) (FLAC decoding for benchmark audio) | MIT |
| Benchmark audio: [LibriSpeech](https://www.openslr.org/12) test-clean and [Multilingual LibriSpeech](https://www.openslr.org/94) test (Spanish, Portuguese), downloaded at benchmark time | CC BY 4.0 |

## Windows platform components (not redistributed)

The app runs on Windows and uses its built-in services: WASAPI audio, Desktop Window Manager (video thumbnails),
Credential Manager, and the Segoe UI and Segoe Fluent Icons fonts. The native speech and language engines need the
Microsoft Visual C++ runtime (version 14.40 or newer), which Windows installs as a system component. None of these
are included in the download.
