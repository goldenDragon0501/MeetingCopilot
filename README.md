# AIVoice Copilot

A Windows desktop assistant for live customer calls (Zoom, Microsoft Teams, Google Meet, Discord, Telegram,
WhatsApp, Workana and other calling apps). While the customer talks, it:

- transcribes what the customer says;
- writes a spoken reply in real time, while they are still talking.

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

**Speed on the test machine.** Measured on a 6-vCPU VPS with no GPU, already about 60% busy with other software
before the app started. In the real app, in a Voice Call, with F8 pressed one second after the customer stops:

- F8 shows the answer within 50 ms;
- its first words appear after about 7 s;
- the complete answer takes about 12 s (medians of 34 turns).

The answer streams in as it is written. A dedicated PC or a GPU shortens this; see [docs/HARDWARE.md](docs/HARDWARE.md) and
the four-mode comparison in DEVELOPMENT_STATUS.md.

![AIVoice Copilot during a call](docs/screenshots/v0.5/3-revealed.png)

## Features

- **Call modes** (header selector), chosen before a session starts:
  - **Video call:** the meeting app's audio plus the customer's live video.
  - **Voice call:** the meeting app's audio, no video.
  - **Audio only:** everything played on the computer (phone link, softphone, speakers); no window to link.
  - **Text:** paste or type the customer's chat messages; nothing is listened to.
- **Customer transcript** (right): only the customer's words, streamed as they speak.
  - Plain text, one line per sentence and a thin rule after each finished one.
  - The sentence being spoken updates in place.
  - The newest words always stay in view.
  - Double-click a sentence to correct it.
- **Live AI Response** (center, top): a spoken reply written *while the customer is still talking*, and rewritten
  when their meaning changes. You can read it without pressing anything.
- **Final Response** (center, bottom): hidden until you press **F8** or **Reveal**.
  - F8 publishes the latest valid prepared answer at once, or streams it if it is still being written. It never
    generates on its own.
  - It never shows an outdated answer or an answer that only repeats the customer.
  - When the customer moves on to a new question, the shown answer stays readable, dimmed and marked **Previous
    response**, while the new answer is prepared. The new answer appears only on the next F8.
  - Buttons: Reveal, Copy, Regenerate, Hide. Drag the handle between the two halves to resize them.
- **Exactly two follow-up questions** (left column, under the videos), phrased the way a native speaker asks on a
  call ("Out of curiosity, …", "How are you handling … today?").
- **Clear conversation** (top of the transcript): clears the transcript, both responses, the follow-up questions and
  the AI's memory of the conversation at any moment, even while the customer is speaking or an answer is being
  written.
  - The stored records of that session are deleted.
  - Listening continues at once, and the customer's next words are processed immediately.
  - Audio from before the clear can never reappear.
- **Text zoom**: the whole window up to 200% (header A−/A+, Ctrl +/−, Ctrl + mouse wheel), plus separate A−/A+ for
  the responses, the transcript and the follow-up questions.
- **Tone**: formal yet conversational, in the customer's language, with no invented experience, prices or deadlines.
- **Video panels**: the customer's live video and your self-view, taken from the meeting window (DWM thumbnails: no
  screenshots, no second camera).
- **Application audio capture** (WASAPI process loopback): only the meeting app is heard. The audio connection is
  shown in the bottom bar. The microphone is optional.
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
   - Optional: **SmolLM3 3B** (1.9 GB) for better Portuguese and Spanish answers. It is slower: run the
     configuration utility first to see whether your computer answers fast enough with it.
   - Optional: the **GPU (Vulkan)** engine, then set *GPU layers* to 99 (used from 0.5.0 on). Run the hardware
     benchmark first: an integrated GPU is not always faster than the CPU.
   - *Engine priority*: BelowNormal (default) keeps speech recognition responsive. Choose Normal if other programs
     keep the CPU busy and answers arrive late. AboveNormal is not recommended: on a busy 6-core machine it slowed
     speech recognition enough to merge customer turns.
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
4. Read the live response while the customer talks. When you are ready to answer, press **F8**.
   **Clear** (top of the transcript) starts a fresh conversation without stopping the session.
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
- [docs/TARGET-PC-SETUP.md](docs/TARGET-PC-SETUP.md): exact installation and measurement steps for the computer
  the app will run on.
- [tools/configuration-utility/](tools/configuration-utility/): compare Qwen2.5 1.5B and SmolLM3 3B, CPU thread
  counts and the GPU (Vulkan) on your computer, and apply the best configuration.
- [tools/validation-kit/](tools/validation-kit/): measure the whole installed app on your computer in every call
  mode with 34 spoken test questions (double-click `Run-Validation.cmd`).
- [docs/REAL-CALL-VALIDATION.md](docs/REAL-CALL-VALIDATION.md): checklist for testing in real calls before relying
  on the app.
- [CHANGELOG.md](CHANGELOG.md)

## Responsible use

Recording or transcribing a call can legally require every participant's consent. AIVoice Copilot asks you to
confirm consent before listening, shows a LIVE indicator while it does, and never speaks or sends anything to the
customer on its own.

## License

MIT. See [LICENSE](LICENSE).
