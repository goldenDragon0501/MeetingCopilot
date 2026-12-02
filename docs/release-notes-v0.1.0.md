First development release of **AIVoice Copilot**, a Windows desktop assistant for live customer calls.

## Download

`AIVoiceCopilot-0.1.0-win-x64.zip`: a self-contained single-file exe. .NET does not need to be installed.

1. Extract the zip.
2. Run `powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop`.
3. Start **AIVoice Copilot** and click **Run simulation** to try it without API keys.

For live calls, add a Deepgram key and a Claude or OpenAI key in **Settings**.

Requirements: Windows 10 version 2004 or later, or Windows 11, on x64. The exe is unsigned, so SmartScreen may
warn on first run.

## What's included

- Three-column interface: video, AI response, and a customer-only live transcript.
- Answers are prepared in the background and stay hidden until you press **F8**, which shows a prepared answer
  instantly. F9 asks for a more detailed answer, F10 for an alternative, and F11 hides it.
- Every answer comes with exactly two follow-up questions. Answers built on outdated content are never shown.
- Captures only the meeting app's audio. Microphone capture is optional.
- Streaming transcription with Deepgram; answers from Claude or OpenAI.
- Live video panels from the meeting window, with no extra camera connection.
- A consent prompt before listening and a LIVE indicator while listening. Audio is never stored.

## Status

Verified on Windows Server 2025:

- build;
- 73 automated tests;
- offline simulation;
- audio capture start and stop;
- install and uninstall.

**Not yet tested:** live Deepgram, Claude or OpenAI calls, and real meeting apps. See
[DEVELOPMENT_STATUS.md](https://github.com/goldenDragon0501/MeetingCopilot/blob/main/DEVELOPMENT_STATUS.md).
