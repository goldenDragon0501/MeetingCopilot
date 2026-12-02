# AIVoice Copilot

A Windows desktop assistant for live customer calls (Zoom, Microsoft Teams, Google Meet, Discord, Telegram,
WhatsApp, Workana and other calling apps). It listens to the **customer's** side of the call, transcribes it in
real time, prepares a suggested spoken answer plus **exactly two follow-up questions** in the background, and keeps
them **hidden until you press F8**.

![AIVoice Copilot with a revealed answer](docs/screenshots/4-second-turn.png)

> Principle: begin reasoning early, reveal only when you ask, never reveal an outdated answer.

## Features

- **Three resizable columns**: video workspace (30%), AI response (40%), live transcript (30%), with drag
  separators and layout presets.
- **Hidden response buffer**: answers are generated speculatively while the customer speaks and held in RAM.
  F8 shows a prepared answer instantly, without a new API request. If the answer is still generating, F8 shows it
  as it streams.
- **Stale-answer protection**: every draft is bound to the transcript turn it was generated from. Fillers such as
  "um, yeah" keep the draft. New requirements or questions invalidate and regenerate it.
- **Customer-only transcript** with timestamps, duplicate prevention, search, inline correction (double-click),
  adjustable font size, and a compact, collapsible waveform.
- **Application audio capture**: captures only the meeting app's audio (Windows process loopback), so
  notifications and music are excluded. Playback-device capture and optional microphone capture are also
  available. Customer and user audio are always kept separate.
- **Streaming speech-to-text** (Deepgram Nova-3, multilingual `language=multi`, interim and final results,
  technical vocabulary, automatic reconnection).
- **AI providers**: Anthropic Claude (official SDK: `claude-haiku-5-5` for quick answers, `claude-opus-5-5` for
  complex or F9 answers), OpenAI or any OpenAI-compatible endpoint, plus an offline mock for simulation.
- **Global shortcuts** that work while the meeting app has focus.
- **Live video panels**: show the customer's and your own video from the meeting window via DWM thumbnails. This
  takes no screenshots, does no OCR and opens no second camera. Crop presets isolate each video tile, and
  *Arrange side by side* is the fallback.
- **Performance panel** with P50/P95/P99 latencies, buffer hit rate, token use, CPU and RAM.
- **Privacy**: a consent dialog appears before live listening and a LIVE indicator stays on while listening. Raw
  audio is never stored. Saving transcripts is off by default, and stored sessions can be deleted. API keys are
  kept in Windows Credential Manager.

## Shortcuts

| Key | Action |
|---|---|
| **F8** | Reveal the latest valid response (publication only, no new request when one is prepared) |
| F9 | Generate a more detailed response |
| F10 | Generate an alternative response |
| F11 | Hide the response |
| Ctrl+F8 | Generate now from the current conversation |
| Ctrl+F9 | Pause / resume AI processing |

All shortcuts can be changed in **Settings → Shortcuts**. If another app already owns a key, a warning banner
names it.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, on x64. Application audio capture requires 2004+.
- For live sessions:
  - a [Deepgram](https://deepgram.com) API key (speech-to-text);
  - an Anthropic **or** OpenAI API key (answers).
- No keys are needed for the offline simulation.

## Install (end users)

1. Download `AIVoiceCopilot-<version>-win-x64.zip` and extract it.
2. In the extracted folder, run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop
   ```
   This installs for the current user under `%LOCALAPPDATA%\Programs\AIVoiceCopilot` and adds Start menu (and
   desktop) shortcuts. Administrator rights are not needed. .NET does not need to be installed: the exe is
   self-contained.
3. Start **AIVoice Copilot**, then click **Run simulation** to try it without any keys.

To uninstall, run `uninstall.ps1` from the install folder. Add `-RemoveData` to also delete settings, stored
sessions and saved API keys.

## Configure API keys

Open **Settings** (gear icon):

- **AI tab**: choose *Anthropic* or *OpenAI* and paste the key. Keys are written to Windows Credential Manager as
  `AIVoiceCopilot:<Provider>` and never to disk files.
  - Model IDs are editable. Defaults: Anthropic `claude-haiku-5-5` (fast) and `claude-opus-5-5` (strong).
  - The OpenAI defaults (`gpt-5-mini` / `gpt-5`) are placeholders; set models your account can use.
  - *OpenAI-compatible base URL* lets you point at another compatible provider.
- **Speech tab**: choose *Deepgram*, paste the key, and optionally add technical vocabulary.
- **Audio tab**: choose *Application* capture and select the meeting app (for example `Zoom`, `ms-teams`, or
  `chrome` for Meet in Chrome). The microphone is optional.
- **Assistant tab**: describe yourself (skills, services, rates you are comfortable quoting). The assistant never
  invents experience, prices or deadlines that are not in this profile or the conversation.
- **Knowledge folder** (Assistant tab): `.md`/`.txt` documents that are searched locally and added to prompts.

Environment variables `ANTHROPIC_API_KEY`, `OPENAI_API_KEY` and `DEEPGRAM_API_KEY` are used when no key is stored.

## Use during a call

1. Join the call in your meeting app as usual.
2. In AIVoice Copilot, click **Link window** and choose the meeting window. Pick crop presets so the top panel
   shows the customer and the bottom panel shows your self-view. Or click **Arrange side by side**.
3. Click **Start AI session** and confirm that participants have been informed.
4. Talk normally. When the readiness pill shows **Ready · press F8**, press **F8** to read the answer and the two
   follow-up questions.
5. **End AI session** stops capture and AI only. **Your call is not affected.**

## Build from source

Requires the .NET 10 SDK.

```powershell
dotnet build AIVoiceCopilot.sln
dotnet test tests\AIVoiceCopilot.Tests
dotnet run --project src\AIVoiceCopilot.App               # normal start
dotnet run --project src\AIVoiceCopilot.App -- --demo     # start the offline simulation immediately
dotnet run -c Release --project tools\AIVoiceCopilot.Benchmarks
powershell -ExecutionPolicy Bypass -File build\publish.ps1 # self-contained win-x64 zip in artifacts\
```

Automated UI verification renders the window off-screen and saves PNGs and metrics. It runs without taking focus,
registering hotkeys or touching saved settings:

```powershell
AIVoiceCopilot.exe --snapshot C:\temp\snapshots
```

Open `AIVoiceCopilot.sln` in Visual Studio 2022 17.14+ (or any IDE with .NET 10 support).

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md): components, data flow, predictive engine, threading.
- [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md): what is done and verified, what is not, and measured performance.
- [CHANGELOG.md](CHANGELOG.md)

## Responsible use

Recording or transcribing a call can legally require every participant's consent. AIVoice Copilot asks you to
confirm consent before listening, shows a LIVE indicator while it does, and never speaks or sends anything to the
customer on its own. It has no stealth mode.
