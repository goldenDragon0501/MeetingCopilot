# Validation kit

Measures the **whole AIVoice Copilot app** on your computer, in every call mode, with the same 34 spoken customer
questions used for the development benchmarks. Use it on the computer you will take calls on, before relying on the
app. The [hardware benchmark](../hardware-benchmark/README.md) measures only the answer model; this kit measures
everything together: capture, speech recognition, live drafting, F8 and the follow-up questions.

It is free and local: no internet connection, no API key, no cost. Your saved settings are not changed and no
conversation is stored.

## Before you start

1. Install AIVoice Copilot 0.5.0 or later.
2. In the app, download the **Balanced** models:
   - Settings → AI: **Qwen2.5 1.5B Instruct**;
   - Settings → Speech: **Nemotron 3.5 multilingual**.
3. Close AIVoice Copilot and any other program that plays sound.
4. Close heavy programs too (browsers with many tabs, games), so the numbers describe the app.
5. On a laptop, plug in the charger.
6. Set the speaker volume **low, but not muted**. The questions are played through the speakers.

## Run it

Double-click `Run-Validation.cmd`, or run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Run-Validation.ps1
```

Each call mode takes about 20–40 minutes for the 34 questions, depending on the computer.

Options:

| Option | Default | Meaning |
|---|---|---|
| `-Modes VoiceCall,Text` | all four | Call modes: `VoiceCall`, `AudioOnly`, `VideoCall` (opens a small test video window), `Text`. |
| `-Turns 12` | 34 | Questions per mode (the first N; latency grows during a long conversation, so 34 is the reference). |
| `-AppExe C:\path\AIVoiceCopilot.exe` | the installed app | Which app to measure. |
| `-OutDir C:\path` | Desktop\AIVoiceCopilot-validation | Where the reports go. |
| `-Model SmolLM3-Q4_K_M.gguf` | qwen2.5-1.5b-instruct-q4_0.gguf | Answer model to measure (from 0.5.1). |
| `-Threads 6` | the app's setting | Engine threads; 0 = automatic (from 0.5.1). |
| `-GpuLayers 99` | the app's setting | 0 = CPU, 99 = GPU (Vulkan) (from 0.5.1). |

The [configuration utility](../configuration-utility/README.md) prints the exact `-Model`, `-Threads` and
`-GpuLayers` it recommends.

## What happens

**Setup, done once.** The 34 English questions are written as speech with the English voices built into Windows,
into `%LOCALAPPDATA%\AIVoiceCopilot\validation`.

**In each call mode, AIVoice Copilot starts in its benchmark mode:**

- a test player plays each question through the speakers, as a customer would speak in a call;
- the app captures the audio, transcribes it and writes its live answer;
- **F8** is pressed one second after the question ends;
- **Text mode** posts each question as a typed message instead.

The questions form one continuous conversation, with a 9-second pause between them.

## Reading the report

`summary-<date>.txt` collects the summary of every mode. Each mode also has its own report, with every question,
the transcript, the answer, the two follow-ups and the timings.

| Line | Meaning |
|---|---|
| speech onset → first customer transcription | How soon the customer's words appear. |
| customer speech end → final transcript | How soon the transcript is complete after they stop. |
| speech end → first useful live sentence | When the live answer has its first complete sentence. Negative values mean it was ready while the customer was still talking. |
| F8 → publication | How fast F8 shows the answer (should be well under 100 ms). |
| F8 → first visible answer text / complete spoken answer / complete with both follow-ups | The waits that matter in a call. |
| customer's last words in the transcript at F8 | Whether the answer used the whole question. |
| valid published answers | Answer plus exactly two follow-up questions. |
| CPU, RAM, background CPU | Load during the run. High background load makes every number slower. |

Send the `AIVoiceCopilot-validation` folder with your feedback. It contains no audio from your calls; only the
synthetic test questions and the app's answers to them.
