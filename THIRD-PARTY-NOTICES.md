# Third-party components

AIVoice Copilot is MIT-licensed, and every component it ships or downloads is open source or openly licensed.
No proprietary cloud service is needed: speech recognition and answer generation run on your computer, or on a
server you run yourself.

## Code shipped with the app

| Component | Used for | License |
|---|---|---|
| [.NET runtime and WPF](https://github.com/dotnet) | Application runtime and user interface | MIT |
| [NAudio](https://github.com/naudio/NAudio) (NAudio.Wasapi) | Audio capture (WASAPI) | MIT |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | .NET bindings for whisper.cpp | MIT |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and [ggml](https://github.com/ggml-org/ggml) | Local speech recognition | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | Optional local session storage | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | SQLite native bindings | Apache 2.0 |
| [SQLite](https://sqlite.org) | Embedded database | Public domain |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) server (bundled in `engine\`) | Local language-model inference | MIT |
| LLVM OpenMP runtime (`libomp.dll`, bundled with llama.cpp) | Multi-threading for llama.cpp | Apache 2.0 with LLVM exception |

## Open models (downloaded on first use)

| Model | Used for | License |
|---|---|---|
| [OpenAI Whisper](https://github.com/openai/whisper) tiny / base / small (ggml conversions by whisper.cpp) | Speech recognition | MIT |
| [Qwen2.5 0.5B / 1.5B Instruct](https://huggingface.co/Qwen) (official GGUF) | Live drafts and answers | Apache 2.0 |
| [Qwen3 4B](https://huggingface.co/Qwen/Qwen3-4B-GGUF) (official GGUF, optional) | Complex questions and F9 | Apache 2.0 |

Download locations are pinned in `src/AIVoiceCopilot.Core/AI/ModelCatalog.cs`. Any other GGUF or Whisper ggml file
placed in `%LOCALAPPDATA%\AIVoiceCopilot\models` can be selected in Settings.

## Development and test tools

| Component | License |
|---|---|
| xUnit | Apache 2.0 |
| Microsoft.NET.Test.Sdk | MIT |
| coverlet | MIT |

## Windows platform components (not redistributed)

The app runs on Windows and uses its built-in services: WASAPI audio, Desktop Window Manager (video thumbnails),
Credential Manager, and the Segoe UI and Segoe Fluent Icons fonts. The native speech and language engines need the
Microsoft Visual C++ runtime (version 14.40 or newer) that Windows installs as a system component. None of these
are included in the download.
