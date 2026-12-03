# AIVoice Copilot

A Windows desktop assistant for live customer calls (Zoom, Microsoft Teams, Google Meet, Discord, Telegram,
WhatsApp, Workana and other calling apps). While the customer talks, it:

- transcribes the conversation;
- shows what it understands;
- drafts a reply in real time.

Press **F8** to get the finished, up-to-date answer plus **two natural follow-up questions**.

It is open source (MIT) and runs on **open models** on your own computer by default:

- streaming speech recognition with Sherpa-ONNX (Nemotron or Zipformer), with Whisper as a fallback;
- answers from Qwen through llama.cpp.

**It costs nothing to run.** Every operating mode is free and works entirely on your computer: no API key, no
subscription, no cloud account. Two paid cloud providers exist as optional integrations and are off by default
(Deepgram Flux for speech, and a cloud model for complex questions). The app never needs them, and they were not
used for any benchmark in this repository.

## Operating modes (Settings → Assistant)

| Mode | Speech recognition | Answer model | Answers |
|---|---|---|---|
| **Maximum Speed** | Fastest for the language: Zipformer for English (set the language to `en`), otherwise Nemotron | Qwen2.5 1.5B Q4_0 | One or two short sentences |
| **Balanced** (default) | Nemotron multilingual (English, Spanish, Portuguese) | Qwen2.5 1.5B Q4_0 | Short for simple questions, longer for complex ones |
| **Maximum Quality** | Nemotron multilingual | Qwen2.5 1.5B Q4_0 | Fuller technical explanations when needed |
| Custom | Your own choices | Your own choices | Your own choices |

The models behind each mode were chosen from measurements, listed in DEVELOPMENT_STATUS.md:

- All three modes use the same answer model. The smaller 0.5B and 0.6B models were faster but failed the quality
  test, and Qwen3 1.7B was not better.
- For English-only calls on a CPU without a GPU, **Maximum Speed** measured the fastest and most accurate end to end.
- Settings from earlier versions are kept as **Custom** until you pick a mode.

On the 6-vCPU test VPS (no GPU), a complete answer takes about 6–10 s after F8, and its first words appear after about
2 s. The answer streams in as it is written. Faster CPUs and GPUs shorten this; see [docs/HARDWARE.md](docs/HARDWARE.md).

![AIVoice Copilot during a call](docs/screenshots/4-second-turn.png)

## Features

- **Live transcript** of the customer, streamed as they speak:
  - each moment of audio is recognised once (true streaming), so text appears in well under a second;
  - the customer's words flow into connected paragraphs; your own speech (optional microphone) is used for context
    and shown only if you turn on **Show me**;
  - the newest words always stay in view (scroll up to read back, then *Jump to live*);
  - double-click a sentence to correct it.
- **Live understanding**: while the customer speaks, the AI panel shows:
  - what kind of turn it is (question, need, concern…);
  - the sentence that matters most;
  - signals such as budget, timeline or technology;
  - the key topics.
- **Live draft (top half)**: a suggested reply starts *while the customer is still talking*:
  - after 4 words when they ask something, otherwise after 7;
  - it is rewritten only when their meaning changes, so elaborations do not throw away a draft in progress.
- **Final response (bottom half)**: **F8** publishes the answer for what was said. An outdated draft is never
  published. F8 does not end the customer's turn: if they keep talking, an updated answer is prepared for the next
  F8.
- **Two follow-up questions**, phrased the way a native speaker asks on a call ("Out of curiosity, …", "How are
  you handling … today?"), shown beside your video.
- **Tone**: formal yet conversational, with natural spoken rhythm and no invented facts about you.
- **Adjustable text**:
  - window-wide text size (header A−/A+, Ctrl +/−, Ctrl + mouse wheel);
  - separate sizes for the answer, the transcript and the follow-up questions.
- **Video panels**: the customer's live video, plus your self-view at half size, taken from the meeting window
  (DWM thumbnails: no screenshots, no second camera).
- **Application audio capture** (WASAPI process loopback): only the meeting app is heard. The microphone is optional.
- **Privacy**:
  - audio never leaves your PC and raw audio is never stored;
  - a consent prompt appears before listening, and a LIVE indicator stays on while listening;
  - there is no stealth mode.

## Open-source stack

| Part | Component | License |
|---|---|---|
| Streaming speech recognition | sherpa-onnx + ONNX Runtime | Apache 2.0, MIT |
| Speech models | NVIDIA Nemotron 3.5 streaming (default, multilingual), Zipformer English | OpenMDW 1.1, Apache 2.0 |
| Speech fallback | OpenAI Whisper weights, run by whisper.cpp (Whisper.net bindings) | MIT |
| Language model | Qwen2.5 1.5B Instruct (default), Qwen2.5 0.5B, Qwen3 1.7B, Qwen3 4B (optional) | Apache 2.0 |
| Inference engine | llama.cpp server, bundled in the release and started by the app on 127.0.0.1 | MIT |
| Audio | NAudio | MIT |
| App | .NET 10 / WPF | MIT |

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). You can also point the app at your own Ollama, llama.cpp,
vLLM or LocalAI server (OpenAI-compatible API).

## Shortcuts

| Key | Action |
|---|---|
| **F8** | Reveal the final response (instant when it is already prepared) |
| F9 | More detailed response |
| F10 | Another take (alternative response) |
| F11 | Hide the response |
| Ctrl+F8 | Generate now from the current conversation |
| Ctrl+F9 | Pause / resume AI processing |
| Ctrl + / Ctrl − / Ctrl 0 | Text size larger / smaller / reset |

Global shortcuts can be changed in **Settings → Shortcuts**.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, on x64.
- An up-to-date Microsoft Visual C++ runtime (14.40 or newer), which most PCs already have. The app warns you if
  it is too old.
- Disk space: about 1.8 GB for the default models.
- Hardware:
  - 6+ cores for the default (Nemotron speech plus the local model);
  - on 4 cores, choose the Zipformer English speech model;
  - more cores or a GPU with the Vulkan engine give faster answers. On the 6-vCPU test machine a complete answer
    takes about 7–12 s and starts appearing 0.5–2.3 s after F8 (see DEVELOPMENT_STATUS.md).

## Install

1. Download `AIVoiceCopilot-<version>-win-x64.zip` and extract it.
2. In the extracted folder, run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop
   ```
   This installs for the current user under `%LOCALAPPDATA%\Programs\AIVoiceCopilot`, with Start menu and desktop
   shortcuts. It needs no administrator rights and no .NET installation.
3. Start **AIVoice Copilot** and click **Run simulation** to see it work right away (no downloads needed).

## First-time setup (once)

Open **Settings** (gear icon):

1. **Speech**: download **Nemotron 3.5 multilingual** (450 MB; English, Spanish, Portuguese and more), or
   **Zipformer English** (300 MB, fastest, English only). **Whisper Base** (60 MB) is the fallback.
2. **AI**: download **Qwen2.5 1.5B Instruct** (1.1 GB). The llama.cpp engine is already included.
   - Optional: **Qwen3 4B** for complex questions and F9.
   - Optional: the **GPU (Vulkan)** engine, then set *GPU layers* to 99. In 0.4.0 the app still uses the bundled
     CPU engine (fixed from 0.5.0).
3. **Audio**: choose *Application* capture and select the meeting app (for example `Zoom`, `ms-teams`, or `chrome`
   for Meet). Turn on the microphone if you want the assistant to follow your side of the conversation.
4. **Assistant**: describe yourself (skills, services, rates you are comfortable quoting). Answers never invent
   experience, prices or deadlines that are not in this profile or the conversation.

Downloaded files are kept in `%LOCALAPPDATA%\AIVoiceCopilot\models`. You can also copy any compatible `.gguf`
or Whisper `.bin` file there and select it.

## Use during a call

1. Join the call in your meeting app as usual.
2. Click **Link window** and pick the meeting window. Use the crop selectors so the customer fills the top panel
   and your self-view sits in the small panel.
3. Click **Start AI session** and confirm that participants have been informed.
4. Watch the live understanding and draft while the customer talks. When you are ready to answer, press **F8**.
5. **End AI session** stops capture and AI only. **Your call is not affected.**

To uninstall, run `uninstall.ps1` from the install folder. Add `-RemoveData` to also delete settings, sessions,
keys and the downloaded models.

## Build from source

Requires the .NET 10 SDK.

```powershell
dotnet build AIVoiceCopilot.sln
dotnet test tests\AIVoiceCopilot.Tests
dotnet run --project src\AIVoiceCopilot.App               # normal start
dotnet run --project src\AIVoiceCopilot.App -- --demo     # start the offline simulation immediately
dotnet run -c Release --project tools\AIVoiceCopilot.Benchmarks
powershell -ExecutionPolicy Bypass -File build\publish.ps1 # self-contained win-x64 zip (with llama.cpp) in artifacts\
```

Verification modes, both of which run without hotkeys, focus changes or touching saved settings:

```powershell
AIVoiceCopilot.exe --snapshot C:\temp\snapshots                    # render the UI off-screen during the simulation
AIVoiceCopilot.exe --selftest-speech question.wav C:\temp\stt.txt  # transcribe a 16 kHz mono WAV with local Whisper
```

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md): components, data flow, live drafting, local engines, threading.
- [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md): what is verified, what is not, and measured performance (before/after).
- [docs/benchmarks/](docs/benchmarks/): raw benchmark outputs and how to reproduce them (`tools/AIVoiceCopilot.LiveBench`).
- [tools/hardware-benchmark/](tools/hardware-benchmark/): measure your own computer and get a recommended mode
  (double-click `Run-Benchmark.cmd`; no developer tools needed).
- [docs/REAL-CALL-VALIDATION.md](docs/REAL-CALL-VALIDATION.md): checklist for testing in real calls before relying
  on the app.
- [CHANGELOG.md](CHANGELOG.md)

## Responsible use

Recording or transcribing a call can legally require every participant's consent. AIVoice Copilot asks you to
confirm consent before listening, shows a LIVE indicator while it does, and never speaks or sends anything to the
customer on its own.

## License

MIT. See [LICENSE](LICENSE).
