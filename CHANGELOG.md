# Changelog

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
