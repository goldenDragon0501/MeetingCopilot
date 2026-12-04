# Hardware benchmark

Measures how fast AIVoice Copilot's local answer model runs on **your** computer, compares the CPU engine with the GPU
(Vulkan) engine, and recommends an operating mode and settings.

It needs only an installed AIVoice Copilot (0.4.0 or later; 0.5.0 recommended) with the answer model downloaded. No
.NET SDK, no API key and no cost. Everything runs on 127.0.0.1. The only internet access is the optional download of the
free llama.cpp Vulkan engine from GitHub: the build that matches the installed app, checked against GitHub's published
SHA-256, saved in the folder the app itself uses (`%LOCALAPPDATA%\AIVoiceCopilot\engine\llama-vulkan`).

## Run it

1. Close AIVoice Copilot, and close heavy programs (browsers with many tabs, games, video encoders).
2. On a laptop, plug in the charger.
3. Double-click `Run-Benchmark.cmd`, or run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Measure-AIVoiceCopilot.ps1
   ```
4. It takes about 5–15 minutes (longer with a GPU, because both engines are measured). The report is saved on your Desktop in `AIVoiceCopilot-benchmark\`.

Options:

| Option | Default | Meaning |
|---|---|---|
| `-Runs 8` | 5 | Measured answers per configuration (plus one warm-up). |
| `-Rounds 3` | 2 | Rounds. Engines alternate between rounds (CPU then GPU, then GPU then CPU) so background load affects both alike. |
| `-Vulkan auto` | auto | `auto`: test the GPU when the computer has one (downloads the engine if missing). `force`: always try. `skip`: CPU only. |
| `-Models a.gguf,b.gguf` | `qwen2.5-1.5b-instruct-q4_0.gguf` | Models to compare, from `%LOCALAPPDATA%\AIVoiceCopilot\models`. |
| `-OutDir C:\path` | Desktop | Where the report goes. |
| `-Force` | off | Run even though AIVoice Copilot is open. |

## What it measures

- **Hardware:**
  - CPU, cores and instruction sets (AVX2 matters, AVX-512 helps);
  - RAM and GPUs;
  - whether it is a virtual machine;
  - power plan and battery;
  - background CPU load before the test.
- **Engines:**
  - the CPU engine bundled with the app;
  - the GPU (Vulkan) engine, all layers on the GPU (`-ngl 99`), when a GPU that can run Vulkan is present (for example
    Intel UHD Graphics 630). Remote-desktop and basic display adapters are ignored.
- **Thread settings:**
  - the app's default;
  - all physical cores (when they differ from logical);
  - one core fewer, which leaves room for speech recognition.
- **Requests:**
  - each request has the same shape as the app's own: system prompt, profile and a customer turn;
  - every answer is exactly 56 tokens.
- **Speeds:**
  - generation speed (tokens/s), which decides how long the answer takes to write;
  - prompt speed (tokens/s), which decides how soon the first words appear.

**A GPU is not assumed to be faster.** Integrated GPUs share memory bandwidth with the CPU and are often slower at
generating text. The report compares the best CPU and the best GPU configuration side by side and recommends the GPU
only when it finished answers at least 10% faster.

The report estimates the time from F8 to the first words and to the complete answer, when F8 is pressed right after
the customer stops. The raw numbers are saved as a CSV.

## Reading the result

| Generation speed | What to expect | Mode |
|---|---|---|
| 25+ tokens/s | Complete answer in about 3 s or less | Balanced or Maximum Quality |
| 12–25 tokens/s | First words in about 1 s, complete answer in a few seconds | Balanced |
| under 12 tokens/s | Answer still streaming when F8 is pressed right after the customer stops | Maximum Speed (English: set the language to `en`) |

These figures are for the answer model alone. In a real call, speech recognition also uses 1–2 cores, so measure the
whole app with the [real-call validation guide](../../docs/REAL-CALL-VALIDATION.md).

**Version note:** in 0.4.0 the app always uses its bundled CPU engine, even when the GPU (Vulkan) engine is
downloaded. If the GPU engine measures faster here, that speed reaches the app only from 0.5.0.
