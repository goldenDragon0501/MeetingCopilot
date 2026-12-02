**AIVoice Copilot 0.3.0** is a performance and quality release. Every change was measured with real audio and real
local-model inference on a 6-vCPU CPU-only machine (see DEVELOPMENT_STATUS.md).

## Download

`AIVoiceCopilot-0.3.0-win-x64.zip` contains a self-contained app, the llama.cpp engine and the streaming speech
runtime.

1. Extract the zip.
2. Run `powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop`.
3. In **Settings**, download:
   - **Speech** → **Nemotron 3.5 multilingual** (or **Zipformer English** on a 4-core PC);
   - **AI** → **Qwen2.5 1.5B Instruct**.

## Highlights (measured)

- **True streaming speech.** Audio is decoded once as it arrives, instead of being re-transcribed. On identical
  audio, the final transcript arrives after:
  - 1.0 s with Nemotron, or 0.6 s with Zipformer (P50, after the customer stops);
  - against 2.2 s for 0.2.0's Whisper.

  Word error rates: Nemotron 5.1% English, 13.2% Spanish, 10.9% Portuguese.
- **Reliable answers.** A grammar plus a better prompt took real Qwen2.5 1.5B answers from 8/24 to 24/24 valid,
  and from 9/24 to 24/24 in the customer's language.
- **Semantic drafts.** Drafts restart only when the customer's meaning changes; there were no unnecessary
  cancellations in the end-to-end test. F8 publishes without ending the customer's turn.
- **Adaptive timing**, all adjustable in Settings:
  - live drafts start after 4–7 words;
  - the end of a sentence is detected after 300–650 ms;
  - request debounce is 100 ms.
- **Optional cloud providers**, off by default: Deepgram Flux (speech) and an OpenAI-compatible cloud model for
  complex questions.
- **Look and transcript:** the dark navy and cyan look is back, and the transcript shows the customer only.

## Known limits

- **The local model is the bottleneck on a CPU-only PC.** A complete answer takes about 7–12 s at about 9 tokens/s.
  F8 shows the first words in 0.5–2.3 s while the rest streams in.
- **Nemotron uses about 3 CPU cores.** On 4-core PCs, use Zipformer English.
- **Not tested:** live meeting audio, a microphone, a GPU, and the cloud AI provider.
