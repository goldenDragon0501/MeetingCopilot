# Changelog

## 0.3.0 (2026-12-02)

Performance and quality release. Every number below was measured on the 6-vCPU test machine; see
DEVELOPMENT_STATUS.md.

### Added

- **True streaming speech recognition** (Sherpa-ONNX, Apache 2.0), now the default:
  - each 20 ms of audio is decoded once, instead of Whisper re-reading the growing sentence;
  - Nemotron 3.5 multilingual covers English, Spanish and Portuguese;
  - Zipformer English is available as the fastest option;
  - Whisper remains the automatic fallback.

  On identical audio the final transcript arrived after 1.0 s at P50 (Nemotron) or 0.6 s (Zipformer), against
  2.2 s for Whisper in 0.2.0.
- **Optional cloud providers, off by default:**
  - Deepgram Flux for speech;
  - any OpenAI-compatible cloud API for complex questions and F9.
- **Real benchmarks** (`tools/AIVoiceCopilot.LiveBench`): local-model inference, speech providers on identical
  audio (en/es/pt with reference transcripts) and the real-time end-to-end pipeline.
- **New metrics:**
  - F8 → first visible answer text;
  - stale drafts rejected at F8;
  - streaming decode time.

### Changed

- **Answer quality (real Qwen2.5 1.5B):**
  - a grammar forces the answer-plus-two-questions format;
  - the prompt shows a concrete example and names the customer's language.

  Valid responses rose from 8/24 to 24/24, and answers in the customer's language from 9/24 to 24/24.
- **Semantic draft restarts** replace the fixed 1.8 s refresh. A draft is restarted only for a new question, a
  correction, a new fact or substantial new content. Unnecessary cancellations went from 1 of 35 to 0 in the
  end-to-end test.
- **F8 is a publication event, not a turn boundary.** If the customer keeps talking, an updated answer is prepared
  for the next F8. Outdated drafts are never published.
- **Adaptive timing:**
  - the live draft starts after 4 words for a question or signal, 7 otherwise;
  - the end of a sentence is detected after 300–650 ms depending on how the sentence ends;
  - request debounce is 100 ms.

  All of these are in Settings.
- **Whisper fallback:** fixed a repetition loop that repeated a sentence and stalled recognition for 15–20 s. Final
  transcript P95 went from 8.0 s to 3.1 s.
- The local engine uses one request slot (prompt prefix always reused) and stays loaded for the whole session.
- **Look:** the dark navy and cyan interface is back, with the 0.2 layout.
- **Transcript:** customer-only by default. Your microphone is used for context; **Show me** displays it.
- Answers are capped at 260 tokens (600 for F9).
- Settings from 0.2 are migrated. Any timing you changed yourself is kept.

### Unchanged decisions (measured)

- **Default model:** Qwen2.5 1.5B stays the default. 0.5B is twice as fast but less accurate (20/24 valid, 68% of
  concepts), and Qwen3 1.7B was not consistently better. Qwen3 1.7B is available in Settings.
- **Thread counts:** reserving CPU cores between the speech model and the language model made the pipeline slower,
  so thread counts stay automatic.

## 0.2.0 (2026-12-02)

Open models only, a live draft while the customer speaks, and a conversation-style interface.

### Changed

- **100% open source, open models.**
  - Speech recognition now runs on your computer with Whisper (whisper.cpp through Whisper.net, MIT).
  - Answers come from open Qwen models (Apache 2.0) through the bundled llama.cpp server (MIT), or from your own
    Ollama, llama.cpp, vLLM or LocalAI server.
  - Removed Deepgram, the Anthropic SDK and the OpenAI cloud defaults. No API key is needed.
  - Added LICENSE (MIT) and THIRD-PARTY-NOTICES.md.
- **AI response area split in two.**
  - Top half: a live draft written while the customer is still talking and refreshed as they add details, with a
    live-understanding strip (what they are doing, the key sentence, budget, timeline and technology signals, topics,
    and an end-of-turn meter).
  - Bottom half: the final response, revealed with F8. An outdated draft is never published.
- **Live transcript.** Speech flows into connected paragraphs instead of timestamped rows. The customer is on the
  left and you are on the right. The newest words stay in view, with *Jump to live* after scrolling up.
- **Tone.** Answers are formal yet conversational, with natural spoken rhythm. Follow-up questions are phrased the
  way a native speaker asks them on a call.
- **Layout.** Your self-view is a half-size tile on the left of a compact card, and the follow-up questions moved
  under it in the left column.
- **Look.** A lighter indigo theme with aurora gradients, glass panels, flowing wave lines and sparkles.
- **Text size.** A window-wide scale (header A−/A+, Ctrl +/−/0, Ctrl + wheel), plus per-panel sizes, including the
  follow-up questions.

### Added

- Model downloads in Settings: Whisper Tiny, Base and Small; Qwen2.5 0.5B and 1.5B; Qwen3 4B; llama.cpp CPU and
  Vulkan. URLs are pinned.
- Visual C++ runtime check with clear advice, because current llama.cpp builds need 14.40 or newer.
- `--selftest-speech <wav> <out>` to verify the packaged speech engine.
- Settings migration from 0.1: cloud providers switch to local ones; other preferences are kept.

### Removed

- `DeepgramStreamingSession`, `AnthropicProvider` and their keys. `uninstall.ps1 -RemoveData` still clears 0.1 keys.


## 0.1.0 (2026-12-02)

First development release.

### Added

- WPF interface:
  - three resizable columns (30/40/30) and four layout presets;
  - premium dark navy theme with glass panels;
  - custom window chrome, header, and bottom control bar.
- Video workspace:
  - live DWM thumbnails of the meeting window, with crop presets and expand/minimize;
  - audio activity meters and a speaking highlight;
  - *Arrange side by side* fallback.
- AI Response area:
  - readiness indicator;
  - large adjustable text;
  - Reveal, Hide, Regenerate, Detailed, Copy and Expand controls;
  - exactly two numbered follow-up questions, each with its own copy button.
- Live transcript:
  - customer-only by default, with timestamps;
  - search, inline correction and font size;
  - collapsible waveform and a duplicate counter.
- Predictive engine:
  - turn analysis and end-of-turn scoring;
  - speculative generation;
  - stale-draft invalidation with cancellation;
  - model routing;
  - a hidden RAM response buffer with F8 publication.
- Global hotkeys (F8, F9, F10, F11, Ctrl+F8, Ctrl+F9) with conflict reporting.
- Audio capture:
  - WASAPI application (process) loopback, device loopback and optional microphone;
  - noise gate, echo guard, and reconnection.
- Deepgram streaming transcription:
  - interim and final results, multilingual, keyterms;
  - reconnection with monotonic timestamps and replay suppression.
- AI providers:
  - Anthropic Claude (official SDK, streaming, effort, prompt-cache breakpoint, server-side refusal fallback);
  - OpenAI-compatible Chat Completions streaming;
  - offline mock.
- Conversation memory (facts plus recent turns) and a local BM25 knowledge base.
- Settings window with keys stored in Windows Credential Manager; consent dialog; optional SQLite session storage
  with deletion.
- Testing and benchmarks:
  - performance panel (P50/P95/P99, buffer availability, tokens, CPU, RAM);
  - benchmark tool;
  - automated off-screen UI snapshot mode;
  - 73 automated tests.
- Self-contained win-x64 publish script, plus per-user install and uninstall scripts.
