# Architecture

## Solution layout

| Project | Target | Responsibility |
|---|---|---|
| `src/AIVoiceCopilot.Core` | `net10.0` | Platform-independent logic: transcript store, turn analysis, predictive engine, response buffer, prompt building and parsing, memory, knowledge retrieval, metrics, settings model, demo script, mock AI. No I/O dependencies. |
| `src/AIVoiceCopilot.Infrastructure` | `net10.0-windows10.0.19041.0` | Windows and network adapters: WASAPI capture (NAudio), Deepgram WebSocket STT, Anthropic SDK and OpenAI-compatible SSE providers, Windows Credential Manager, SQLite persistence, settings file, meeting-window discovery and arrangement. |
| `src/AIVoiceCopilot.App` | `net10.0-windows10.0.19041.0`, WPF | UI, view models, global hotkeys, DWM video thumbnails, session orchestration, dialogs, snapshot verification mode. |
| `tests/AIVoiceCopilot.Tests` | xUnit | Unit and integration tests, including real WASAPI activation on the host. |
| `tools/AIVoiceCopilot.Benchmarks` | console | Stopwatch-based P50/P95/P99 benchmarks and speculation scenarios. |

Third-party dependencies are limited to NAudio.Wasapi (audio), Anthropic (official Claude SDK) and
Microsoft.Data.Sqlite (optional persistence). MVVM helpers are hand-written to avoid a framework dependency.

## Data flow

```
 Meeting app audio ──► WasapiAudioSource (process loopback, 16 kHz mono PCM16, 20 ms chunks)
                          │  bounded channel, DropOldest (capture never blocks)
                          ▼
                       Gate pump: noise gate + echo guard + mute (silence = zeroed, stream stays continuous)
                          │  bounded channel
                          ▼
                       DeepgramStreamingSession (persistent WebSocket, interim/final, reconnect, monotonic timestamps)
                          │  TranscriptUpdate
                          ▼
 Microphone (optional) ─► same pipeline, separate channel, Speaker.User

                       PredictiveEngine  ◄── EngineCommand (F8…Ctrl+F9 via RegisterHotKey, UI buttons)
                          │  single consumer over one bounded channel (ordered, lock-free turn state)
                          ├─► TranscriptStore (dedupe, revisions)          ──► UI transcript (customer only)
                          ├─► TurnAnalyzer (intent, complexity, end-of-turn score)
                          ├─► KnowledgeBase (BM25, prefetched on interim text)
                          ├─► ConversationMemory (facts + recent turns)
                          └─► AI request task (thread pool) ──► IAiProvider stream ──► StreamingResponseParser
                                                                     │
                                                                     ▼
                                                              ResponseBuffer (RAM)
                                                 state events ──► UI readiness pill (no text)
                                                 RevealedChanged ──► UI answer + 2 follow-ups (only after F8)
```

## Predictive engine

The engine handles transcript updates and commands one at a time, in order, on a single logical consumer. AI
requests run concurrently and write only to the thread-safe `ResponseBuffer`.

1. **Turn tracking.** A customer turn is the customer's final segments since the turn began plus the live interim.
   A new turn starts when the customer speaks after:
   - the user revealed the answer;
   - the user spoke (microphone context); or
   - a pause longer than `TurnGapMs` (8 s).
2. **End-of-turn scoring** (`TurnAnalyzer`, ~8 µs) combines:
   - question marks and question openers (English, Spanish, Portuguese);
   - the provider's `speech_final` / `UtteranceEnd` flags;
   - silence duration;
   - trailing conjunctions ("and", "because"), which lower the score;
   - a mid-utterance penalty: gaps between interim updates are not real silence.
3. **Speculative start.** A draft starts when:
   - the score is at least 0.75 (immediately); or
   - the score is at least 0.45 after 250 ms without transcript changes.

   Restarts are rate-limited (400 ms). One model runs per request; parallel fan-out is not used by default.
4. **Model routing.** Simple inquiries go to the fast model. Complex ones (two or more technical terms, several
   questions, or more than 45 words) and F9 go to the strong model. You can disable this to always use the fast
   model.
5. **Invalidation.** `BasisComparer.IsMaterialChange` treats a draft as stale when:
   - at least two new content words arrived (fillers are ignored);
   - a question appeared; or
   - the content similarity drops below 0.7.

   Stale drafts are cancelled through their `CancellationToken`. Late tokens are ignored because the buffer
   accepts content only from the current or visible draft.
6. **Publication (F8).** `ResponseBuffer.TryReveal` checks the draft's turn and basis against the current turn
   text, then:
   - **Ready**: publishes instantly (no network);
   - **Generating**: makes it visible and keeps streaming;
   - **nothing valid**: starts a request with `reveal: true` (counted as a buffer miss).
7. **Validation.** A response is valid only with an answer and exactly two follow-up questions. A malformed
   response is retried once, then marked Failed and never shown as Ready.

Buffer states: `Listening → Analyzing → Generating → Ready → Published`, plus `Invalidated` and `Failed`.

## Prompting

- The system prompt is constant, so Anthropic can cache it (it carries `cache_control`; caching applies once it
  exceeds the model's minimum cacheable prefix). The prompt requires:
  - natural, concise, pronounceable speech in the customer's language;
  - no invented experience, capabilities, prices, deadlines or customer requirements;
  - output as `<answer>…</answer><q1>…</q1><q2>…</q2>`, generated in one request.
- The user message is ordered from stable to volatile: profile, meeting topic, retrieved reference material,
  conversation memory, then the current customer turn and the per-request instructions.
- Claude requests use `output_config.effort` (`low` on the fast route, `medium` on the strong route). On Opus and
  Sonnet 5.5 they enable the server-side refusal fallback (`fallbacks: "default"`). A `refusal` stop reason marks
  the draft Failed.

## Conversation memory

`ConversationMemory` keeps:

- facts extracted locally by regex: requirements, budget, timeline, technology, decisions, unresolved questions;
- the last 4 turns verbatim (with your actual words when the microphone is consented, otherwise the revealed
  suggestion);
- one-line digests of older turns.

Context is capped at 6,000 characters, so prompt size stays flat on long calls instead of resending the whole
transcript.

## Audio capture

- `WasapiRecorderBuilder.WithProcessLoopback(pid, IncludeTargetProcessTree)` captures the meeting app and its
  child processes. For browsers this is the main window process, so renderer and audio-service children are
  included.
- `WithFormat(16 kHz, 16-bit, mono)` lets the Windows audio engine convert the format, so no resampler is needed
  in-process.
- Reconnection:
  - capture errors retry with exponential backoff (0.5 s up to 5 s);
  - default-device changes and device removal trigger a restart (`MMDeviceNotificationClient`);
  - when the target process exits, the source re-resolves the meeting app by name.
- Echo guard: when the customer channel is active and the microphone is more than 6 dB quieter, the mic chunk is
  silenced as speaker bleed.

## Video

`DwmVideoSurface` registers a DWM thumbnail of the meeting window into a panel rectangle. The compositor draws it
on the GPU, so the app takes no screenshots, does no OCR and opens no camera. A crop preset selects the source
sub-rectangle (customer tile or self-view), and the aspect ratio is preserved by letterboxing. If tile extraction
is impractical, `MeetingWindows.Arrange` places the real meeting window on the left 30% of the screen and the
assistant on the remaining 70%.

## Threading and performance

- Capture threads (NAudio, MMCSS) only copy and enqueue. Gate, STT send and receive, engine, and AI each run as
  separate tasks connected by bounded channels.
- The UI receives state through `Dispatcher.InvokeAsync`. Revealed content is dispatched at `Send` priority, and
  the analysis display at `Background`.
- Meters render at about 30 fps from frozen brushes, and the transcript list is virtualized (recycling). The only
  visual effects are opacity and gradients; there are no blur effects.
- `LatencyMetrics` keeps a ring of 4,096 samples per metric. Percentiles are computed only on demand.

## Security and privacy

- Keys live in Windows Credential Manager (generic credentials, per user), with environment variables as a
  fallback. They never appear in settings files or logs.
- Raw audio is never written. Transcript persistence (SQLite) is opt-in and can be deleted per session or
  entirely.
- A consent dialog appears before every live session (and microphone consent when the mic is on). A LIVE indicator
  shows while listening. Ctrl+F9 pauses, the Audio switch mutes, and End AI session stops everything.
- Nothing is spoken or sent to the customer automatically. There is no hidden or stealth mode.
