# Architecture

## Solution layout

| Project | Target | Responsibility |
|---|---|---|
| `src/AIVoiceCopilot.Core` | `net10.0` | Platform-independent logic: transcript store and paragraph flow, streaming speech segmentation, turn analysis and live understanding, predictive engine, response buffer, prompts and parsing, memory, knowledge retrieval, metrics, model catalog, settings model, demo script, mock AI. No I/O dependencies. |
| `src/AIVoiceCopilot.Infrastructure` | `net10.0-windows10.0.19041.0` | Windows and engine adapters: WASAPI capture (NAudio), Whisper recognition (Whisper.net / whisper.cpp), local llama.cpp server management, OpenAI-compatible streaming client, model downloads, Credential Manager, SQLite, settings file and migration, meeting-window discovery. |
| `src/AIVoiceCopilot.App` | `net10.0-windows10.0.19041.0`, WPF | UI, view models, global hotkeys, DWM video thumbnails, session orchestration, settings with model downloads, snapshot and speech self-test modes. |
| `tests/AIVoiceCopilot.Tests` | xUnit | Unit and integration tests, including real WASAPI activation and real Whisper recognition on the host. |
| `tools/AIVoiceCopilot.Benchmarks` | console | Stopwatch-based P50/P95/P99 benchmarks and speculation scenarios. |

Every dependency is open source: NAudio (MIT), Whisper.net and whisper.cpp (MIT), Microsoft.Data.Sqlite (MIT) and
the llama.cpp server (MIT, bundled as a separate program). The models are openly licensed: Whisper is MIT, and
Qwen2.5 and Qwen3 are Apache 2.0. No proprietary SDK or cloud API is used.

## Data flow

```
 Meeting app audio ──► WasapiAudioSource (process loopback, 16 kHz mono PCM16, 20 ms chunks)
                          │  bounded channel, DropOldest (capture never blocks)
                          ▼
                       Gate pump: noise gate + echo guard + mute (silence is zeroed, so the stream stays continuous)
                          │
                          ▼
                       StreamingSpeechSession (energy VAD → utterances)
                          │  every ~0.7 s of new speech: re-recognise the utterance → interim text
                          │  after 650 ms of silence (or 12 s): recognise once more → final text
                          ▼
                       WhisperRecognizer (whisper.cpp, encoder context sized to the audio, one pass at a time)
                          │  TranscriptUpdate
 Microphone (optional) ─► same pipeline, separate channel, Speaker.User
                          ▼
                       PredictiveEngine  ◄── EngineCommand (F8…Ctrl+F9 via RegisterHotKey, UI buttons)
                          │  single consumer over one bounded channel (ordered, lock-free turn state)
                          ├─► TranscriptStore (dedupe, revisions) ──► TranscriptFlow ──► paragraphs (customer left, you right)
                          ├─► TurnAnalyzer ──► LiveUnderstanding (headline, focus sentence, signals, key terms)
                          ├─► KnowledgeBase (BM25), ConversationMemory (facts + recent turns)
                          └─► AI request task ──► IAiProvider stream ──► StreamingResponseParser
                                                     │
                                                     ▼
                                              ResponseBuffer (RAM)
                              LiveChanged ──► live draft (top half, streams while the customer talks)
                              RevealedChanged ──► final response + 2 follow-ups (bottom half, after F8)
```

## Speech recognition (Whisper, on this computer)

Whisper is a batch model, so `StreamingSpeechSession` turns it into a streaming recognizer:

- **Utterance detection.** A 20 ms chunk is speech when its level is at or above `SpeechThresholdDb` (−45 dBFS
  by default). A 240 ms pre-roll keeps the first syllable.
- **Live text.** While someone speaks, the growing utterance is recognised again about every 700 ms and published
  as interim text, so words appear as they are said.
- **Final text.** After 650 ms of silence, or at 12 s for long monologues, the utterance is recognised once more and
  published as a final result. A silence-ended final carries `SpeechFinal`, which raises the end-of-turn score.
- **Speed.** `WhisperRecognizer` shrinks Whisper's encoder context to the audio length, in 128-frame buckets. On the
  test CPU this made a 9.5 s clip take about 2 s instead of about 4.8 s. Recognition passes are serialised across
  channels because they are CPU-bound.
- **Falling behind.** When recognition falls behind real time, interim passes are skipped; finals are never skipped.
- **Noise.** Whisper's annotations (`[BLANK_AUDIO]`, `(music)`) and noise-only outputs are dropped. If an interim
  guess turns out to be noise, an empty final withdraws it (`TranscriptChangeKind.InterimRemoved`).

## Language model (open models)

There are three providers (`AiProviderKind`):

- **LocalEngine** (default). `LocalLlmEngine` starts the bundled llama.cpp `llama-server.exe`:
  - with the selected GGUF model, one process per model file;
  - on `127.0.0.1` at a free port;
  - inside a kill-on-close job object, so the engine never outlives the app.

  The app then talks to it over the OpenAI-compatible API. Running the engine as a separate process means a native
  crash cannot take the UI down, and CPU, CUDA and Vulkan builds are interchangeable. The model is loaded when a live
  session starts, so the first answer does not wait for it. Requests add `cache_prompt` (prefix reuse) and
  `chat_template_kwargs.enable_thinking=false`, so Qwen3 does not spend seconds reasoning.
- **OpenAICompatible**: your own Ollama, llama.cpp, vLLM or LocalAI server. The API key is optional. For Qwen3 model
  names, `/no_think` is appended. `<think>` blocks are always stripped by the parser.
- **Mock**: offline scripted provider for the simulation, tests and benchmarks.

`ModelCatalog` pins the download URLs of the models and of the llama.cpp release (`b12918`). Downloads go to
`%LOCALAPPDATA%\AIVoiceCopilot\models` (`.part` file, then rename). The CPU engine ships inside the release zip;
the Vulkan GPU build can be downloaded from Settings.

`RuntimeCheck` warns when the system `msvcp140.dll` is older than 14.40. Current whisper.cpp and llama.cpp builds
are compiled with Visual Studio 17.10 or later, and crash with an access violation on older runtimes. This was
observed on the build machine.

## Predictive engine: live draft and final response

The engine handles transcript updates and commands one at a time, in order. AI requests run concurrently and write
only to the thread-safe `ResponseBuffer`.

1. **Turn tracking.** A customer turn is the customer's final segments since the turn began, plus the live interim.
   A new turn starts when the customer speaks after any of these:
   - you revealed the answer;
   - you spoke;
   - a pause longer than 8 s.
2. **End-of-turn scoring** (`TurnAnalyzer`, about 9 µs) combines:
   - question marks and question openers (English, Spanish, Portuguese);
   - end-of-speech flags and silence;
   - trailing conjunctions;
   - a mid-utterance penalty.
3. **Live drafting** (`PredictionSettings.LiveDrafting`, on by default). A draft starts as soon as the turn has at
   least `LiveMinWords` (7) words, even mid-sentence.
   - While the customer keeps talking, new material is folded in by restarting the draft, at most once every
     `LiveRefreshIntervalMs` (1.8 s). This gives a slow local model time to stream something useful.
   - Between refreshes, the previous draft stays on screen, dimmed when it is outdated.
4. **End-of-turn preparation.** When the turn ends, a stale draft is restarted immediately (400 ms rate limit), so the
   final answer reflects everything that was said.
5. **Model routing.** Complex questions and F9 go to the strong model when one is configured; everything else goes
   to the fast model.
6. **Invalidation.** `BasisComparer.IsMaterialChange` treats a draft as stale when any of these is true:
   - at least two new content words arrived (fillers are ignored);
   - a question appeared;
   - content similarity dropped below 0.7.
7. **Publication (F8).** `ResponseBuffer.TryReveal` checks the draft's turn and basis against the current turn text:
   - Ready → shown instantly (no request);
   - Generating → shown while it streams;
   - outdated or missing → a fresh request, shown as it streams.

   The live draft is a preview; only F8 publishes, and never an outdated draft.
8. **Validation.** A response is valid only with an answer and exactly two follow-up questions. A malformed response
   is retried once, then marked Failed.

Buffer states: `Listening → Analyzing → Generating → Ready → Published`, plus `Invalidated` and `Failed`.
`LiveChanged` carries the current draft's content for the top half. `RevealedChanged` carries the published response
for the bottom half.

## Prompting

- **System prompt.** It is constant, so prefix caching works. It asks for:
  - a **formal yet conversational** voice: polished and warm, with contractions and smooth spoken transitions;
  - a brief acknowledgement before the answer;
  - 2 to 4 sentences with no lists or markdown;
  - the customer's language;
  - no invented facts about you, your prices or deadlines;
  - two follow-up questions that sound like a native speaker on a call, with example openings and phrasing to avoid;
  - output as `<answer>…</answer><q1>…</q1><q2>…</q2>`.
- **User message.** Ordered from stable to volatile: profile, meeting topic, reference material, conversation memory,
  what the customer just said, and per-request instructions. When the customer may still be mid-thought, the model is
  told to respond to what has been said so far.

## Live transcript

`TranscriptFlow` turns segment changes into speaker paragraphs:

- consecutive segments from the same person join into one flowing paragraph;
- a new paragraph starts when the other person speaks, or after a 25 s pause.

`ParagraphText` renders a paragraph as one text block: finished sentences solid, words still being recognised in
italics. Double-clicking a sentence edits that segment. The list follows the newest words; scrolling up pauses
following and shows *Jump to live*.

## User interface

- **Left column:**
  - the customer's video, filling the column;
  - a compact card with your self-view (half size, on the left);
  - the follow-up questions below the card.
- **Centre:**
  - the live understanding strip and live draft (top half);
  - the final response (bottom half);
  - the action bar.

  The live draft can be switched off, which gives the final response the whole area.
- **Right:** the transcript paragraphs.
- **Text size:** a window-wide scale (applied to the AI, transcript and follow-up panels, not to the video
  thumbnails), plus separate sizes for the answer, the transcript and the follow-ups.
- **Look:** a lighter indigo theme with aurora gradients (teal, sky, violet, rose), translucent glass panels, flowing
  wave lines and sparkles in the background. All of these are static vector shapes; the only animations are opacity
  pulses.

## Audio capture and video

These are unchanged from 0.1:

- WASAPI process loopback of the meeting app's process tree, with device loopback and microphone as alternatives;
- format conversion by the Windows audio engine;
- reconnection on device changes;
- echo guard for the microphone;
- video panels as DWM thumbnails of the meeting window, with crop presets.

## Threading and performance

- Capture threads only copy and enqueue. Gate, recognition, engine and AI each run as separate tasks connected by
  bounded channels.
- The UI receives state through `Dispatcher.InvokeAsync`. The transcript list is virtualized.
- `LatencyMetrics` keeps a ring of 4,096 samples per metric. Percentiles are computed on demand.

## Security and privacy

- Speech recognition and the default language model run on this computer, so audio and transcripts never leave it.
  The optional self-hosted server is one you control.
- An optional server key is stored in Windows Credential Manager, never in files.
- Raw audio is never written. Transcript persistence (SQLite) is opt-in and can be deleted.
- A consent dialog appears before every live session, and a LIVE indicator shows while listening. Nothing is spoken or
  sent to the customer automatically. There is no hidden or stealth mode.
