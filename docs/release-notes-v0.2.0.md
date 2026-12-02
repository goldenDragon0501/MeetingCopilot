**AIVoice Copilot 0.2.0** runs entirely on open models and open-source software, writes its reply while the
customer is still talking, and shows the conversation as a natural, two-sided transcript.

## Download

`AIVoiceCopilot-0.2.0-win-x64.zip` contains a self-contained app and the bundled llama.cpp engine. .NET does not
need to be installed.

1. Extract the zip.
2. Run `powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop`.
3. Start **AIVoice Copilot** and click **Run simulation** to try it straight away.

For live calls, download the open models once in **Settings**: **Speech** → Whisper Base (60 MB), and **AI** →
Qwen2.5 1.5B Instruct (1.1 GB). No API keys are needed.

Requirements: Windows 10 2004+ or Windows 11 (x64), with an up-to-date Visual C++ runtime (14.40 or newer). The app
warns you if yours is older. The exe is unsigned, so SmartScreen may warn on first run.

## What's new

- **Open models only.**
  - Speech: Whisper, MIT, running on your PC.
  - Answers: Qwen, Apache 2.0, through llama.cpp, MIT.
  - You can also use your own Ollama, llama.cpp, vLLM or LocalAI server.
  - Deepgram and the Claude and OpenAI cloud APIs were removed.
- **Live draft and final answer.** The top half of the AI panel drafts a reply while the customer speaks and shows
  what the assistant understands. Press **F8** to get the finished, up-to-date answer in the bottom half.
- **Natural tone.** Answers are formal yet conversational, and follow-up questions sound like a native speaker
  asking them.
- **Conversation transcript.** Connected paragraphs with the customer on the left and you on the right. It always
  scrolls to the newest words.
- **New layout and look.** Your video is half size, with the follow-up questions underneath. The theme is lighter,
  with artistic aurora details.
- **Adjustable text.** Ctrl + / Ctrl −, or A− / A+ in the header and in each panel.

## Status

Verified on Windows Server 2025:

- build;
- 90 automated tests;
- real Whisper speech recognition, including from the packaged exe;
- the offline simulation and its UI;
- install.

**Not yet tested:** answers from a real local model on this build machine (its Visual C++ runtime is too old for
current llama.cpp, and running the engine was not permitted in the build environment), live meeting audio, and the
microphone. See [DEVELOPMENT_STATUS.md](https://github.com/goldenDragon0501/MeetingCopilot/blob/main/DEVELOPMENT_STATUS.md).
