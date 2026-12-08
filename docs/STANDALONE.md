# AIVoiceCopilot.exe — standalone build (0.5.3)

One file. Download `AIVoiceCopilot.exe`, double-click it. Nothing else is installed or downloaded: the .NET
runtime, the speech engines, the llama.cpp engines and the default models are inside the executable. There is no
Python: the app is .NET 10 / WPF.

| | |
|---|---|
| File | `AIVoiceCopilot.exe` (Windows 10/11 x64) |
| Size | 2,055,625,460 bytes (1.91 GiB) |
| SHA-256 | `f3b4ece8f428986a02da261e4038d0d505b9f83da58561125700e0819182ecd7` |
| Build | `artifacts\AIVoiceCopilot-0.5.3-standalone\` (not in git; the file is 2 GB) |

## What is inside

Size report of the build (`docs/benchmarks/2026-12-08-v0.5.3-standalone-size.txt`):

| Part | Bytes |
|---|---:|
| .NET single-file bundle: app code, .NET 10 runtime, WPF, native speech libraries (sherpa-onnx, onnxruntime, whisper.cpp, SQLite), compressed | 82,630,713 |
| llama.cpp b12918 `llama-server`, CPU build (`engine\`) | 49,818,992 |
| llama.cpp b12918 `llama-server`, Vulkan GPU build (`engine-vulkan\`) | 91,575,155 |
| Language model: Qwen2.5 1.5B Instruct Q4_0 (the default for every mode) | 1,066,227,232 |
| Speech model: Nemotron 3.5 streaming int8 (default "auto": English, Spanish, Portuguese and more) | 682,215,685 |
| Speech model: Zipformer English streaming int8 (the "fastest" speech option) | 73,252,129 |
| Speech model: Whisper Base q5_1 (fallback speech) | 59,707,625 |
| License notices | 5,757 |
| Payload index (paths, offsets, SHA-256) and trailer | 11,081 |
| Identical files stored once (the CPU libraries of the Vulkan build equal the CPU build's) | −49,818,909 |
| **Total** | **2,055,625,460** |

Models are the exact files the app downloads from the pinned URLs in `ModelCatalog` (sizes checked at build time);
nothing was replaced by a smaller model. Left out, and still downloadable from Settings:

- **SmolLM3 3B** (1.9 GB), **Qwen3 4B** (2.5 GB), Qwen3 1.7B, Qwen2.5 0.5B, Qwen2.5 1.5B Q4_K_M, Whisper Tiny and
  Small: optional, not used by the default settings. With SmolLM3 the file would be 3.97 GB, just under the 4 GB that
  Windows can start; with Qwen3 4B it could not run at all.
- The Zipformer fp32 encoder (261 MB): never loaded when the int8 encoder is present.
- llama.cpp tools other than `llama-server` (CLI, bench, quantize…).

## How it works

```
AIVoiceCopilot.exe = [.NET single-file bundle, compressed, 83 MB] [engines + models, uncompressed, 1.97 GB] [index] ["AIVCPAY1"]
```

1. **.NET bundle.** `dotnet publish -p:Standalone=true`: self-contained single file with
   `IncludeAllContentForSelfExtract`. On first launch .NET unpacks it (176 MB, 405 files) into
   `%TEMP%\.net\AIVoiceCopilot\<hash>`, so the native speech libraries load from plain files as in the normal build.
2. **Payload.** `build\publish-standalone.ps1` appends the engines and models after the bundle, then a JSON index
   (path, offset, length, SHA-256 of every file). On first launch the app shows a progress window ("Preparing
   AIVoice Copilot — first launch only"), copies the payload into `%LOCALAPPDATA%\AIVoiceCopilot\builtin\<id>`,
   checks every SHA-256 and opens normally. Later launches only check that the files are there. A new
   `AIVoiceCopilot.exe` (different files) unpacks into a new folder and removes the old one.
3. **Model lookup.** `ModelStore` uses the built-in files first; Settings lists them as "Built in", and never offers to
   download or delete them. Optional models are still downloaded on request into `%LOCALAPPDATA%\AIVoiceCopilot\models`.
4. **Settings** are written to `%APPDATA%\AIVoiceCopilot\settings.json`, never into the executable.

Why not the alternatives (measured on this build):

- **Everything in the .NET bundle, compressed** (first attempt, 1.69 GB): the first launch showed **no window for
  47.8 s** while .NET decompressed 2 GB.
- **Everything in the .NET bundle, uncompressed**: the .NET bundler wrote a **0-byte file** without reporting an error
  (2.06 GB is over its 2 GB limit). The build script now fails if the bundle is smaller than 50 MB.
- **UPX**: not used. It cannot compress a .NET single-file bundle (it would break the bundle offsets), compressing
  quantized model weights gains little, and UPX-packed executables are a common antivirus false positive.
- **PyInstaller**: not applicable (no Python).

## Build

Requirements: Windows x64, .NET 10 SDK, the default models downloaded once by the app (Settings → AI / Speech), which
puts them in `%LOCALAPPDATA%\AIVoiceCopilot\models`, and the Vulkan engine (Settings → AI → engines).

```powershell
powershell -ExecutionPolicy Bypass -File build\publish-standalone.ps1
# or with another source folder holding models\ and engine\:
powershell -ExecutionPolicy Bypass -File build\publish-standalone.ps1 -Source D:\aivc-sources
```

Output: `artifacts\AIVoiceCopilot-0.5.3-standalone\AIVoiceCopilot.exe`, `.sha256` and `size-report.txt` (about 70 s).
The script fails if any file is left beside the exe, if the .NET bundle failed, or if the exe reaches 4 GB.

## Test results (2026-12-08)

Tested on the development VPS (Windows Server 2025, 6 vCPU, 12 GB RAM, no GPU, no microphone), **not on a clean
Windows installation**. To approximate one, the standalone exe was copied alone into an empty folder and started with:

- the developer's `%LOCALAPPDATA%\AIVoiceCopilot` (all models and engines) and `%APPDATA%\AIVoiceCopilot` (settings)
  renamed away, so no external model, engine or setting could be found;
- `PATH` reduced to `C:\Windows\System32;C:\Windows` and no `DOTNET_ROOT` (no .NET SDK or runtime reachable);
- `HTTP_PROXY`/`HTTPS_PROXY` pointed at a closed local port (every internet request fails), and every TCP connection
  of the app, the engine and the test player recorded during the run.

| Check | Result |
|---|---|
| 1. Starts on Windows | Yes |
| 2. No Python | Yes (none used; .NET runtime inside the exe; no SDK on the path) |
| 3. No external model files | Yes: engine run from `…\builtin\0.5.3-8e0271d2f7e4\engine\llama-server.exe`, models from the same folder |
| 4. No internet | Yes: 0 connections other than loopback during a full spoken session (proxy blocked; not a physical disconnect) |
| 5. AI model initialises | Yes |
| 6. Speech recognition initialises | Yes (Nemotron, the "auto" default) |
| 7. Microphone input | **Not tested**: the VPS has no microphone (only a virtual speaker) |
| 8. System audio input | Yes: the customer's voice captured from another app's audio (loopback) |
| 9. Live transcription | Yes, 6/6 spoken turns |
| 10. Live AI response | Works, but under this run's CPU load live text appeared before F8 in only 2 of 6 turns (5 of 6 in the run of the first standalone build); 0 of 163 live updates repeated the customer |
| 11. F8 reveals the final response | Yes; hidden before F8 in 6/6 |
| 12. Exactly two follow-up questions | Yes, 6/6 |
| 13. Clear during an active conversation | Yes: transcript 4 → 0 lines during generation, answer and follow-ups removed (self-render run of the exe) |
| 14. Listening continues after Clear | Yes: new speech transcribed 2.5 s later, session still running |
| 15. Settings persist after restart | Yes: a saved value (transcript font 19) kept after closing and restarting |
| 16. CPU inference | Yes (`engine\`, GPU layers 0) |
| 17. Intel UHD 630 GPU | **Not verified**: no GPU here. The bundled Vulkan engine starts and lists no Vulkan device on this machine |
| Automated tests | 271 passed (9 new packaging tests: built-in lookup, never deleting built-in files, CPU/Vulkan engine choice, payload round trip, damaged-file detection, no payload in development builds, build settings) |

Startup and memory (same machine):

| | Result |
|---|---|
| First launch of a newly copied exe: Windows Defender scans the 2 GB file before Windows starts it | ~17 s with no window (measured 23.2 s to the first window, vs 5.8 s for the same file once scanned) |
| First launch: progress window → models unpacked and verified (1.93 GB, 68 files) | 8.6 s |
| First launch: double-click → main window | 34.5 s |
| Later launches → main window | 5.8 s when .NET unpacks its 176 MB part again; 2.5 s with nothing to unpack (measured on the first standalone build) |
| RAM: app idle | 113–146 MB working set |
| RAM: during a call | app 919 MB peak, model engine 1,855 MB |
| Disk after first launch | 2.06 GB exe + 1.93 GB `builtin` + 0.18 GB .NET unpack |

Latency of the spoken run (`docs/benchmarks/2026-12-08-v0.5.3-standalone-voicecall.txt`): F8 → first text P50
6.0 s, complete with follow-ups P50 14.6 s. Other software used 2.45 of the 6 cores during this run (5.92 of 6 busy),
so these numbers are worse than the development build's on a quieter run the day before (P50 4.2 s / 9.9 s); they
show the exe works, not its speed. The 1–3 s target is not met on this VPS.

## Known limitations

- **Not tested on a clean Windows PC.** The results above come from the development machine with its data hidden.
  Before a release: copy only `AIVoiceCopilot.exe` to a PC (or VM) that never had the app, .NET or the models,
  disconnect it from the network, and run checks 1–17 — including the microphone and the Intel UHD 630 (Settings →
  AI → GPU layers > 0).
- **Size and disk use.** 2.06 GB to download, about 4.2 GB of disk after the first launch (the exe plus the unpacked
  copy). The models must be real files because llama.cpp and onnxruntime open them by path.
- **First launch** takes ~35 s here, of which ~17 s is Windows Defender scanning the new file with no window shown
  (the app cannot show anything before Windows starts it). The exe is not code-signed; SmartScreen may warn about an
  unrecognised app on the first run.
- **Antivirus.** Defender (real-time protection on) did not flag the exe or the unpacked engines during these tests.
  No protection was disabled. Other antivirus products may be stricter about a large unsigned executable that unpacks
  programs (`llama-server.exe`) into `%LOCALAPPDATA%`.
- **Optional models** (SmolLM3, Qwen3) are not embedded; choosing one in Settings downloads it (internet needed then).
- If `%TEMP%` is cleaned, .NET unpacks its 176 MB part again on the next launch (a few seconds); the models in
  `%LOCALAPPDATA%\AIVoiceCopilot\builtin` are not affected.
