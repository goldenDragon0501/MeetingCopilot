# Architecture

## Solution layout

| Project | Target | Responsibility |
|---|---|---|
| `src/AIVoiceCopilot.Core` | `net10.0` | Platform-independent logic. See the list below. |
| `src/AIVoiceCopilot.Infrastructure` | `net10.0-windows10.0.19041.0` | Windows and engine adapters. See the list below. |
| `src/AIVoiceCopilot.App` | `net10.0-windows10.0.19041.0`, WPF | UI, view models, global hotkeys, DWM video thumbnails, session orchestration, settings with model downloads, snapshot and speech self-test modes. |
| `tests/AIVoiceCopilot.Tests` | xUnit | Unit and integration tests, including real WASAPI activation and real Whisper recognition on the host. |
| `tools/AIVoiceCopilot.Benchmarks` | console | Offline P50/P95/P99 micro-benchmarks (buffer, engine, mock pipeline). |
| `tools/AIVoiceCopilot.LiveBench` | console | Real benchmarks: local model inference, speech providers on identical audio, and the end-to-end pipeline. |

**Core** (no I/O dependencies) contains:

- transcript store and paragraph flow;
- speech sessions: Whisper re-recognition, true streaming, adaptive endpointing;
- turn analysis, semantic change detection and live understanding;
- the predictive engine and response buffer;
- prompts, language detection and response parsing;
- memory, knowledge retrieval and metrics;
- the model catalog and settings model;
- the demo script and the mock AI.

**Infrastructure** contains:

- WASAPI capture (NAudio);
- Sherpa-ONNX streaming recognition;
- Whisper recognition (Whisper.net / whisper.cpp);
- the Deepgram Flux client (optional);
- local llama.cpp server management;
- the OpenAI-compatible streaming client and the tiered local/cloud provider;
- model downloads (`.gguf`, `.bin`, `.tar.bz2`);
- Credential Manager, SQLite, the settings file and its migration;
- meeting-window discovery.

By default every component is open source and every model is openly licensed (see THIRD-PARTY-NOTICES.md). Two
proprietary cloud providers are optional and off by default: Deepgram Flux for speech, and a cloud
OpenAI-compatible API for complex questions.

## Data flow

```
 Meeting app audio ──► WasapiAudioSource (process loopback, 16 kHz mono PCM16, 20 ms chunks)
                          │  bounded channel, DropOldest (capture never blocks)
                          ▼
                       Gate pump: noise gate + echo guard + mute (silence is zeroed, so the stream stays continuous)
                          │
                          ▼
              ┌─ IncrementalSpeechSession ── SherpaOnnxRecognizer (true streaming, each chunk decoded once)
   speech ────┼─ StreamingSpeechSession ─── WhisperRecognizer (re-recognises the growing utterance)
   provider   └─ DeepgramFluxSession ────── Deepgram Flux WebSocket (optional cloud; Flux detects end of turn)
                          │  TranscriptUpdate (interim, final; end of utterance after an adaptive 300–650 ms silence)
 Microphone (optional) ─► same pipeline, Speaker.User (context only; not shown in the transcript by default)
                          ▼
                       PredictiveEngine  ◄── EngineCommand (F8…Ctrl+F9 via RegisterHotKey, UI buttons)
                          │  single consumer over one bounded channel (ordered, lock-free turn state)
                          ├─► TranscriptStore (dedupe, revisions) ──► TranscriptFlow ──► customer paragraphs
                          ├─► TurnAnalyzer ──► LiveUnderstanding (headline, focus sentence, signals, key terms)
                          ├─► KnowledgeBase (BM25), ConversationMemory (facts + recent turns)
                          └─► AI request task ──► IAiProvider stream ──► StreamingResponseParser
                                                     │  (local llama.cpp; strong tier optionally to a cloud API)
                                                     ▼
                                              ResponseBuffer (RAM, revision-checked)
                              LiveChanged ──► live draft (top half, streams while the customer talks)
                              RevealedChanged ──► final response + 2 follow-ups (bottom half, after F8)
```

## Speech recognition

The provider is chosen in Settings → Speech. If the chosen provider is not ready (model not downloaded, no key),
the Whisper fallback is used (`SpeechProviderPlan`).

### Sherpa-ONNX streaming

`SherpaOnnxRecognizer` runs a streaming transducer through sherpa-onnx (Apache 2.0) and ONNX Runtime (MIT), using
one of two models:

- **Zipformer English** (Apache 2.0, int8 encoder): the English model;
- **Nemotron 3.5 streaming 0.6B** (OpenMDW, int8, 320 ms chunks): multilingual, covering English, Spanish,
  Portuguese and other languages. It is chosen automatically for non-English languages.

`IncrementalSpeechSession` feeds every 20 ms chunk to the decoder exactly once. The decoder keeps its own state, so
partial text appears as soon as the model emits it, and the accumulated audio is never transcribed again. At the
end of an utterance the decoder is flushed (0.6 s of tail padding) and a fresh stream starts.

Technical vocabulary (Settings → Speech) is passed to the recognizer as hotwords (contextual biasing with modified
beam search). The terms are tokenised against the model's own `tokens.txt`, so no extra vocabulary file is needed.

### Whisper

Whisper is a batch model. `StreamingSpeechSession` re-recognises the growing utterance about every 450 ms of new
speech to produce interim text, and recognises it once more at the end of the utterance. It shrinks Whisper's
encoder context to the audio length. When recognition falls behind real time, interim passes are skipped; finals
are never skipped.

### Deepgram Flux (optional cloud)

`DeepgramFluxSession` streams 80 ms frames to `wss://api.deepgram.com/v2/listen`:

- `flux-general-en` for English, `flux-general-multi` with a language hint otherwise;
- technical terms are sent as `keyterm` parameters.

Flux reports partial text (`Update`) and decides the end of turn itself (`EndOfTurn`), which becomes a final with
`SpeechFinal`. Audio leaves the computer, so the app labels this provider as proprietary and off by default.

### Adaptive end of utterance (all local providers)

An energy detector (−45 dBFS, 240 ms pre-roll) finds speech. `AdaptiveEndpointing` picks the silence that ends an
utterance from the words so far:

| Words so far | Silence (default range 300–650 ms) |
|---|---|
| Ends with a question mark | 300 ms (the minimum) |
| Ends a sentence | about 420 ms |
| Unclear | about 475 ms |
| Trails off on "and", "because", "um", or the pt/es equivalents | 650 ms (the maximum) |

The range is configurable in Settings → Speech.

## Language model

There are three providers (`AiProviderKind`):

- **LocalEngine** (default). `LocalLlmEngine` starts the bundled llama.cpp `llama-server.exe`:
  - with the selected GGUF model, one process per model file;
  - on `127.0.0.1` at a free port;
  - inside a kill-on-close job object;
  - with a single request slot (`-np 1`), so every request reuses the cached prompt prefix.

  The model is loaded when a live session starts and **stays loaded** between requests. Requests add:
  - `cache_prompt` (prefix reuse);
  - `chat_template_kwargs.enable_thinking=false`;
  - a **GBNF grammar** that only allows `<answer>…</answer>`, then `<q1>…</q1>`, then `<q2>…</q2>`.
- **OpenAICompatible**: your own Ollama, llama.cpp, vLLM or LocalAI server. The API key is optional.
- **Mock**: offline scripted provider for the simulation, tests and benchmarks.

The cloud model for complex questions is optional (`AiSettings.CloudForComplex`). When it is enabled,
`TieredAiProvider` routes requests by tier:

- strong-tier requests (complex questions and F9) go to a cloud OpenAI-compatible API;
- everything else stays on the local model.

`ModelCatalog` pins the download URLs:

- Whisper models;
- Sherpa streaming models (`.tar.bz2`, extracted with SharpZipLib and System.Formats.Tar);
- Qwen2.5 0.5B / 1.5B, Qwen3 1.7B and Qwen3 4B;
- llama.cpp release `b12918` (CPU and Vulkan).

## Predictive engine: live draft and final response

The engine handles transcript updates and commands one at a time, in order. AI requests run concurrently and write
only to the thread-safe `ResponseBuffer`. Every draft carries its turn id, the transcript revision and the exact
customer text it was built from (its basis), and has its own cancellation token.

1. **Turn tracking.** A customer turn is the customer's final segments since the turn began, plus the live interim.
   A new turn starts only when:
   - you speak (with the consented microphone used for context); or
   - the customer pauses for more than 8 s.

   **F8 is a publication event, not a conversation boundary.** If the customer keeps talking after F8, the same
   turn continues. When their meaning changes, an updated answer is prepared in the background, and the published
   one stays on screen until the next F8.
2. **End-of-turn scoring** (`TurnAnalyzer`, microseconds) combines:
   - question marks and question openers (English, Spanish, Portuguese);
   - end-of-speech flags and silence;
   - trailing conjunctions;
   - a mid-utterance penalty.
3. **Adaptive start.** A live draft starts mid-sentence:
   - after `LiveMinWordsMin` (4) words once the customer asks something, makes a request or raises a concern, or
     mentions a budget, timeline, technology or decision;
   - otherwise after `LiveMinWordsMax` (7) words.

   Speculative preparation at the end of a turn waits `DebounceMs` (100 ms) of quiet unless the end-of-turn score is
   already high.
4. **Semantic restarts** (`BasisComparer.ChangesMeaning`) replace the fixed 1.8 s refresh of 0.2. A running draft is
   cancelled and restarted only when new speech changes what a good answer would say:
   - a new question;
   - a correction or negation ("actually", "not", "instead", and the pt/es equivalents);
   - a new concrete fact: a number, budget, timeline, technology, requirement or decision;
   - substantial new content: at least 3 content words and 30% of the draft's basis;
   - earlier words rewritten (content similarity below 0.7).

   Elaborations and fillers keep the current draft running, so a slow local model gets to finish it. When a restart
   is needed it happens immediately, subject only to a 150 ms guard (`MinRestartIntervalMs`).

   The 0.2 behaviour (`SemanticRestart = false` with `FixedRefreshIntervalMs = 1800`) is kept only for before/after
   benchmarks.
5. **Model routing.** Complex questions and F9 go to the strong model (local, or cloud when enabled). Everything
   else goes to the fast local model.
6. **Publication (F8).** `ResponseBuffer.TryReveal` re-checks the current draft against the current turn text:
   - Ready → shown instantly (no request);
   - Generating → shown while it streams;
   - outdated or missing → a fresh request, shown as it streams.

   An outdated draft (same turn but meaning changed) is rejected and counted (`buffer.stale_rejected`), so an
   outdated answer is never published.
7. **Validation.** A response is valid only with an answer and exactly two follow-up questions. A malformed response
   is retried once, then marked Failed.

Metrics:

| Metric | Meaning |
|---|---|
| `stt.final_latency_ms` | Recognition time for a final |
| `stt.stream_decode_ms` | Decode time per 20 ms chunk |
| `ai.time_to_first_token_ms` | Request → first token |
| `ai.complete_ms` | Request → complete response |
| `reveal.f8_to_first_text_ms` | F8 → answer text on screen |
| `buffer.reveal_hit` / `_streaming` / `_miss` | Prepared-response availability |
| `buffer.invalidations` | Draft cancellations |
| `buffer.stale_rejected` | Outdated drafts refused at F8 |

## Prompting

- **System prompt.** It is constant, so prefix caching works. It asks for:
  - a formal yet conversational voice;
  - a brief acknowledgement, then 2 to 4 sentences;
  - no invented facts;
  - two native-sounding follow-up questions.

  It ends with a concrete example of the three-tag format. Small models copied the previous placeholder text
  ("spoken answer") verbatim.
- **User message.** Ordered from stable to volatile: profile, meeting topic, reference material, conversation memory,
  what the customer just said, and per-request instructions.
  - `LanguageGuess` detects Portuguese and Spanish turns, and the instructions then name the language explicitly.
  - Non-English questions are told to use native openings rather than the English examples.

## Live transcript

`TranscriptFlow` groups segments into speaker paragraphs. By default only the customer is shown. Your own consented
speech is used for context and turn-taking; the **Show me** toggle shows it on the right. Interim words are
italic. The list follows the newest words, and scrolling up pauses following and shows *Jump to live*.

## User interface

Dark navy and cyan, in three columns:

- **Left column:**
  - the customer's video;
  - a compact half-size self-view card;
  - the follow-up questions.
- **Centre:**
  - the live understanding strip and the live draft (top half);
  - the final response (bottom half);
  - the action bar.
- **Right:** the customer transcript.

Text size is adjustable window-wide and per panel.

Settings exposes every timing used in this document:

- **Speech:** provider, streaming model, end-of-sentence silence min/max, Whisper refresh, speech level and keyterms.
- **Assistant:** start words for questions and for small talk, request debounce, restart guard, and semantic restarts.
- **AI:** local models, your own server, and the optional cloud model.

## Audio capture and video

These are unchanged:

- WASAPI process loopback of the meeting app's process tree, with device loopback and microphone as alternatives;
- format conversion by the Windows audio engine;
- reconnection on device changes;
- echo guard for the microphone;
- video panels as DWM thumbnails of the meeting window, with crop presets.

## Threading and performance

- Capture threads only copy and enqueue. Gate, recognition, engine and AI each run as separate tasks connected by
  bounded channels.
- The two speech channels share one streaming model and decode one at a time.
- The UI receives state through `Dispatcher.InvokeAsync`. The transcript list is virtualized.
- `LatencyMetrics` keeps a ring of 4,096 samples per metric. Percentiles are computed on demand.

## Security and privacy

- By default, speech recognition and the language model run on this computer, so audio and transcripts never leave
  it.
- The optional cloud providers are off by default and clearly labelled:
  - **Deepgram Flux** sends audio to Deepgram;
  - the **cloud model** receives the customer's words for complex questions only.
- Keys are stored in Windows Credential Manager, never in files.
- Raw audio is never written. Transcript persistence (SQLite) is opt-in and can be deleted.
- A consent dialog appears before every live session, and a LIVE indicator shows while listening. Nothing is spoken or
  sent to the customer automatically. There is no hidden or stealth mode.
