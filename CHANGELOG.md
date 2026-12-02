# Changelog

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
