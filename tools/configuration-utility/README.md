# Configuration utility

Finds the fastest way to run AIVoice Copilot's answer model on **your** computer, and compares the two candidate
models:

- **Qwen2.5 1.5B**, the default model.
- **SmolLM3 3B**, which gave better Portuguese and Spanish answers in development, but took about twice as long on
  the test server.

It tests:

- the CPU engine with several thread counts;
- the GPU (Vulkan) engine, for example on Intel UHD Graphics 630.

It uses the app's real prompts, answer format and quality checks, then recommends a model and settings. With
`-Apply`, it writes them to the app's settings.

It is free and local. The only downloads are the free files it needs:

- SmolLM3 3B (1.9 GB), if it is not in the models folder yet;
- the Vulkan engine (about 40 MB), when a GPU is present.

Each file is checked against its published SHA-256.

## Before you start

1. Install AIVoice Copilot 0.5.1 and start it once.
2. In Settings → AI, download **Qwen2.5 1.5B Instruct**. You can also download SmolLM3 3B there, or let the
   utility do it.
3. Update the graphics driver from intel.com. The Vulkan engine needs a current driver.
4. Close AIVoice Copilot, browsers and other heavy programs.
5. On a laptop, plug in the charger.
6. Set Windows to the Balanced or High performance power plan.

## Run it

Double-click `Compare-Configurations.cmd`, or run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1          # measure and recommend
powershell -ExecutionPolicy Bypass -File .\Compare-Configurations.ps1 -Apply   # ... and write the settings
```

It takes about 30–60 minutes. The report is saved in `Desktop\AIVoiceCopilot-configuration`.

| Option | Default | Meaning |
|---|---|---|
| `-Threads 0,4,6,8,12` | automatic, physical−2, physical, physical+2, logical | CPU thread counts to test (0 = llama.cpp chooses). On an i5-10400: 0, 4, 6, 8, 12. |
| `-Vulkan auto\|skip\|force` | auto | Test the GPU engine when a real GPU is present. |
| `-Rounds 2` | 2 | Speed-sweep rounds, in reverse order each time. |
| `-Full` | off | Stage 2 with all 102 questions in English, Portuguese and Spanish, instead of the 25 Portuguese and Spanish ones. |
| `-SkipQuality` | off | Stage 1 (speed) only. |
| `-Apply` | off | Write the recommended model, threads and GPU layers to the app's settings. A backup is kept next to `settings.json`. |

## What it measures

**Stage 1: speed of every configuration.**

- **Questions:** 6 (2 English, 2 Portuguese, 2 Spanish), for each model and each configuration.
- **Configurations:**
  - the CPU engine with each thread count;
  - the GPU engine with the whole model on the GPU (GPU layers 99).
- **Timings:**
  - time to first token;
  - first spoken sentence;
  - complete response (answer and both follow-ups);
  - generation speed.
- **Choosing the best configuration for each model:**
  - The GPU is chosen only if it completed answers at least 10% faster than the best CPU setting.
  - A thread count is chosen only if it beat automatic by more than 10%.

**Stage 2: speed and quality in the chosen configuration.**

- **Questions:** the 25 Portuguese and Spanish technical questions of the development benchmark. This is the same
  set used for the model comparison in DEVELOPMENT_STATUS.md, so the results can be compared directly.
- **Measured:**
  - the timings above;
  - expected concepts mentioned;
  - answers that only ask questions back;
  - answers in the customer's language;
  - echoes;
  - invented commitments.

**Recommendation rule.**

- **SmolLM3 3B** is recommended only when both of these hold in stage 2:
  - it is fast enough for a live call: complete response P50 ≤ 6 s and P95 ≤ 12 s;
  - it answered better: more expected concepts, or fewer answers that only ask back.
- **Otherwise:** Qwen2.5 1.5B.

The rule is printed with the numbers, so you can apply your own judgement.

## Afterwards

The utility runs the model engine alone. In a call, speech recognition shares the CPU, so finish with the validation
kit, using the command the report prints:

```powershell
Run-Validation.cmd -Modes VoiceCall,Text -Model <model file> -Threads <n> -GpuLayers <0 or 99>
```

Send both folders: `Desktop\AIVoiceCopilot-configuration` and `Desktop\AIVoiceCopilot-validation`. They contain only
test questions and the model's answers, no audio from your calls.
