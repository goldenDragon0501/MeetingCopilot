# Changelog

## 0.5.3 standalone executable (development, 2026-12-08; not released, not production-ready)

One `AIVoiceCopilot.exe` (2,055,625,460 bytes) with the .NET runtime, native speech libraries, the llama.cpp CPU and
Vulkan engines and the default models (Qwen2.5 1.5B Q4_0, Nemotron 3.5 streaming, Zipformer English, Whisper Base)
inside: no install, no downloads, no internet. Details, size breakdown and test results: `docs/STANDALONE.md`.

- `build\publish-standalone.ps1`: .NET single-file bundle (app, runtime, native libraries; compressed, 83 MB) plus an
  uncompressed payload appended to the exe (engines and models, SHA-256 per file, identical files stored once).
- `EmbeddedPayload`: on first launch the payload is copied into `%LOCALAPPDATA%\AIVoiceCopilot\builtin\<id>` behind a
  progress window, every file verified; later launches reuse it. `ModelStore` uses built-in files first, shows them
  as "Built in" in Settings, and never downloads or deletes them.
- Measured alternatives: all files in the .NET bundle compressed gave a 47.8 s first launch with no window; uncompressed,
  the .NET bundler silently wrote a 0-byte exe (over its 2 GB limit). The script now fails on both.
- Tested on the development VPS with its models, engines and settings hidden, no .NET on the path and internet requests
  blocked: the spoken Voice Call session, F8, two follow-ups, Clear, settings after restart all worked, with no
  non-loopback connection. Not tested: a clean Windows PC, a microphone, an Intel GPU.
- Tests: 271 (9 new packaging tests). The rolling-draft timing test uses a 500 ms simulated prompt read (was 150 ms),
  so it no longer fails when the machine is busy.

## 0.5.3 (development, 2026-12-07; not released, not production-ready)

Live responses while the customer is still speaking: the live panel answers what the customer has said so far and
refreshes as they keep talking, instead of waiting for them to stop.

- **Cause.** Live drafts already started after 4–7 words, but every change of meaning cancelled the running draft. The
  local engine cannot stop a request while it reads the prompt, so each cancellation cost ~4 s of waiting. In the 0.5.2
  Voice Call run, 17 of 23 drafts were cancelled before their first sentence, and no turn had live text before the
  customer stopped (0/6).
- **Rolling live drafts** (`PredictionSettings.RollingLiveDrafts`, on by default). While the customer is still
  talking, a running draft is not replaced until it has written its spoken answer; then the next draft starts on the
  latest words. Once the customer stops, an outdated draft restarts at once, as before. F8 behaviour is unchanged: it
  publishes only a draft that still matches the whole turn.
- **Audio signal for "still speaking"** (`PredictiveEngine.MarkCustomerVoice`, `VoicePauseMs` 600 ms). The transcript
  lags the audio by 1–3 s; using it alone kept drafts waiting after the customer had stopped, and F8 then had to start a
  new answer in all 6 turns (complete answer P50 11.3 s). The capture loop now reports each voiced customer chunk.
  Without audio (text input, tests) the transcript rule is used.
- **Measured** (real app, Voice Call, the same 6 spoken statements, real speech recognition and Qwen2.5 1.5B on the
  shared VPS with 5.7 of 6 cores busy; `docs/benchmarks/2026-12-07-v0.5.3-voicecall-rolling-voice.txt`):

  | | 0.5.2 | 0.5.3 |
  |---|---|---|
  | 30-second monologue: first live text | after speech end | 25.3 s before speech end |
  | Short statements (5–8 s): live text before speech end | 0/5 | 0/5 |
  | F8 → first text (P50) | 4.3 s | 4.2 s |
  | F8 → complete with follow-ups (P50 / P90) | 8.7 s / 12.9 s | 9.9 s / 16.9 s |
  | F8 had to start a new answer | 0/6 | 0/6 |
  | Drafts cancelled before their first sentence | 17 | 10 |
  | Live updates that repeated or spoke as the customer | 0 of 419 | 0 of 399 |

  Single runs on a shared machine; the F8 differences are within this VPS's run-to-run noise (generation speed 9–14
  tokens/s between runs). The 1–3 s target is not met here.
- **Limits.** On this machine a draft needs ~4 s from start to its first sentence, so a statement shorter than ~8 s still
  ends before the first live answer appears. Answers to statements stay generic with the 1.5B model ("I'd recommend
  starting with a simple … platform" in 3 of 6 turns).
- **Tests.** 262 (5 new): live answers are written and refreshed during continuous speech (and none without rolling
  drafts), a draft is kept until its answer is written, and the audio signal decides whether the customer is speaking.
  `Live_draft_restarts_as_soon_as_the_meaning_changes…` now runs with rolling drafts off (it tests the restart rule).
- Screenshots: `docs/screenshots/v0.5.3/` (live answer while the customer speaks, before and after F8).

## 0.5.2 (development, 2026-12-04; not released, not production-ready)

Correction: the live and final responses repeated the customer instead of replying. Reported from the running app: a
customer said "I translate videos from Japanese to English, adapting the meaning, tone and cultural nuances." and both
response panels showed that sentence.

- **Cause.** The panels were bound correctly: both show only the AI draft's answer, never the transcript. The text came
  from the model, through two gaps:
  - The prompt treated every turn as a question ("Address exactly what the customer asked", "a clear yes or no"), and
    its only example was a hosting question. Reproduced with Qwen2.5 1.5B on 15 new statements without a question
    (en/pt/es, no profile): exact copies, restatements ("Entendo, então, você vende móveis artesanais…"), first-person
    claims of the customer's work, and AWS hosting advice for a bakery.
  - The echo check ran only on the finished answer. While streaming, every partial answer went to the live panel and
    the F8 buffer unchecked, so F8 during streaming could publish it.
- **Prompt.** Statements get their own short reminder after the customer's words ("They told you this; they did not
  ask anything…", with an opener in the reply language). The system prompt says who is speaking and has a second,
  statement example. The instruction block before the customer's words stays identical within a turn (prompt cache).
  Telling the 1.5B model to "acknowledge" a statement made it worse (5 of 15 copied word for word), so the wording asks
  for its own reaction instead.
- **Streaming guard** (`EchoGuard.ValidateAnswer`), run on every streamed update before any text reaches the live
  panel or the F8 buffer:
  - finished sentences that copy the customer (80% of the words) or, after a statement, restate it or speak as the
    customer ("I translate videos…", "Trabalho como editor…") are removed; the rest of the answer stays;
  - an unfinished sentence that could still become one is held back until it can be judged (6 words or its end);
    normal openings stream at once;
  - a regeneration (once, with a perspective note) happens only when almost nothing of the answer is left; if the
    retry still has nothing, a neutral acknowledgement keeps the two follow-ups from appearing without an answer;
  - answers to questions may reuse the customer's terms ("Yes, I work with React…", "Sure, I can integrate your ERP
    with Salesforce…"); a follow-up question that only copies the customer is dropped.
- **Earlier answers and prompt wording.** In the real app (spoken statements, one after another), the model reused its
  previous suggestion for unrelated turns: a bakery and a furniture shop both got "translation software like Google
  Translate or DeepL". The conversation log shows it its earlier suggestions (append-only, for prompt caching; left
  unchanged). The guard now also removes a sentence copied from an earlier suggested answer when the customer is on
  another subject, and a sentence that copies the prompt's own reminder wording ("Let's start with your own short
  reaction…").
- **Tried and reverted:** keeping a running draft until it shows text (up to 6 s) before new speech restarts it. On
  this server it produced no live text while the customer spoke either, and F8 more often found the held draft
  outdated and started a new request.
- **Clear Conversation button.** The transcript header put the title and the buttons in one cell: a narrow or zoomed
  column covered or pushed out the button. The buttons now have their own column (the title shortens instead) and the
  transcript column has a minimum width of 230 px.
- **Measured** (this server, not the target PC; one sample per turn):
  - statements, raw model output before the guard (same guard rule applied to both runs): answers with a sentence
    the guard removes 4/15 → 2/16; customer's language 15/15 → 16/16; expected concepts 93% → 100%; off-topic advice
    (DeepL, AWS hosting for a bakery) gone in the reviewed answers. An intermediate wording that put an English opener
    in the reminder dropped Portuguese/Spanish to 11/15; the final one names the opener in the reply language;
  - 102 inquiries (regression check): concepts 83% (0.5.1: 85%), language 101/102, answers that only ask back 11
    (0.5.1: 8). Within the spread of single runs, but not better.
- Tests: 257 (36 new: guard, prompt, streaming, F8, follow-ups, Clear, a 30-second turn, earlier answers, static
  binding checks).
- Tools: `LiveBench llm --set statements [--no-profile]`; the app's `--bench-callmode … --screenshots <dir>`.

## 0.5.1 (test prerelease, 2026-12-04; not production-ready)

Everything up to commit c9c7a09, which came after the 0.5.0 package and is described in the 0.5.0 section below:

- append-only conversation memory (prompt caching);
- the engine message-loop fix;
- the engine priority setting;
- the answer-first rule;
- the streaming price guard.

New in 0.5.1:

- **The customer's budget is no longer judged.** "O orçamento de 25.000 reais também é suficiente" promised that a
  budget was enough before anyone knew the scope.
  - **Prompt:** a turn that mentions a budget tells the model not to judge it and to say what the cost depends on.
  - **Guard:** an answer that still says the budget is enough is abandoned while streaming, then regenerated once with
    an explicit note.
  - **Why a guard is needed:** in a quick check, Qwen2.5 1.5B still judged the budget in 5 of 6 budget answers
    despite the instruction ("within a budget of five thousand dollars", "Sí, es realista").
  - **Last resort:** if the retry still does it, the sentence is removed. If nothing else is left, a neutral sentence
    in the customer's language says it depends on the scope.
  - **Languages:** English, Portuguese and Spanish phrasings are covered. Questions and hedged clauses ("it depends
    on…") are not treated as promises.
- **SmolLM3 3B** can be downloaded in Settings → AI. It answered Portuguese and Spanish best (96% of expected
  concepts), but measure its speed on your PC first. The default stays Qwen2.5 1.5B.
- **Configuration utility** (`tools/configuration-utility`): compares Qwen2.5 1.5B and SmolLM3 3B with several CPU
  thread counts and the Vulkan GPU engine. It uses the app's real prompts, measures speed and quality, and
  recommends a configuration. `-Apply` writes it to the settings, with a backup.
- **Validation kit:** `-Model`, `-Threads` and `-GpuLayers` measure the whole app in the configuration the utility
  recommended. The benchmark report header shows the threads and GPU layers.
- **Guide:** [docs/TARGET-PC-SETUP.md](docs/TARGET-PC-SETUP.md) gives exact installation and measurement steps for the
  target computer.

## 0.5.0 (development prerelease, 2026-12-04; not production-ready)

### Added

- **Previous response:** when the customer moves on to a new question, the shown final answer stays readable, dimmed
  and marked "PREVIOUS RESPONSE · press F8 for the answer to the new question". The new answer is prepared
  meanwhile and appears only on F8. A previous response is never revealed again and never counts as the answer to
  the current question. Clear removes it, and a new reveal replaces it.
- **Instant restart after Clear:** each speech channel gets a conversation generation number and the exact audio
  position of the clear. At that position it drops the half-heard utterance and starts a new one. The customer's
  next words are processed at once instead of after the old sentence ends. Results from older audio are still
  discarded.
- **Benchmark metrics** (`--bench-callmode`):
  - time to the first customer transcription, the first live AI text and the first complete live sentence;
  - F8 → publication, F8 → first text, F8 → complete answer, F8 → both follow-ups;
  - CPU and RAM.

  `LiveBench llm` also reports the first complete sentence, generic introductions ("Great question!") and
  invented experience.
- **Clear conversation** button in the transcript header. It works at any moment: while the customer speaks, while
  recognition or generation runs, or with an answer waiting for F8. It clears:
  - the transcript and partial text;
  - the live and final responses and both follow-up questions;
  - the conversation memory, running generations and duplicate-detection state;
  - the stored records of the session.

  Capture, speech recognition, the loaded model, settings and knowledge keep running. Speech captured before the
  clear is cut off by its audio position, so late or buffered recognition cannot bring deleted words back.
- **Text zoom up to 200%** (header A−/A+, Ctrl +/−, Ctrl + mouse wheel), plus separate text size buttons for the
  live/final response, the transcript and the follow-up questions.
- **Engine priority setting** (Settings → AI): Normal, BelowNormal (default), Low, AboveNormal. Measured on a
  loaded 6-core machine: AboveNormal took CPU from speech recognition and merged turns, so it is not recommended.
  Normal helps when other programs keep the CPU busy.
- **Latency stages in the call-mode benchmark:**
  - dispatch;
  - waiting for the engine;
  - uncached prompt tokens and prompt processing;
  - generation speed;
  - first token → first sentence;
  - follow-up time;
  - restarts and regenerations, with their reasons and cost;
  - background CPU from other software.

  The report is written turn by turn, so an interrupted run keeps its results.
- **Validation kit** (`tools/validation-kit`): measures the installed app on the target PC in every call mode with
  the 34 spoken benchmark questions, and writes one summary.
- **Hardware benchmark** (`tools/hardware-benchmark`): compares the CPU and Vulkan engines on the same model.
- **Call modes**, selected in the header, next to the layout:
  - **Video call:** the 0.4 behaviour.
  - **Voice call:** meeting app audio, video panels released.
  - **Audio only:** everything played on the computer, such as a phone link or softphone; no window to link.
  - **Text:** paste or type the customer's chat messages under the transcript; nothing is captured and no speech
    model is loaded.

  F8 publication, the two follow-up questions, duplicate and staleness checks work the same in every mode.

### Changed

- **Layout corrections:**
  - The center column is split into **Live AI Response** (always visible, streamed while the customer speaks) and
    **Final Response** (hidden until F8 or Reveal), with a drag handle to resize them.
  - The "hearing" line, keyword chips and turn meter are removed.
  - Action bar: Reveal, Copy, Regenerate, Hide.
- **Customer transcript:**
  - Plain text on the panel, one line per sentence and a thin rule after each finished one.
  - The partial text updates the current line in place.
  - Customer speech only.
  - No bubbles, timestamps, speaker labels, search box or waveform.
- **Auto-scroll:** the newest text always stays in view in the transcript, the live response and the final response.
- **The audio connection** is shown in the bottom bar.
- **New question, new answer only on F8:** the first draft for a new question moves the shown answer to "Previous
  response" (see Added). Late words of the same question, such as a transcript catching up after F8, keep the
  shown answer; the updated answer waits for the next F8. A short "ok" alone changes nothing.
- **The local model engine runs at below-normal Windows priority by default**, so speech recognition keeps up while
  the model generates. In a same-session benchmark (Voice Call, 34 turns) answers completed just as fast (P50 11.6 s
  both), and the customer's last words were in the transcript at F8 in 31/34 turns instead of 15/34.
- **Prompt order:** the instructions now come before the customer's words, with a one-line reminder after them. A
  draft restarted while the customer keeps talking re-reads about 25 prompt tokens instead of about 45.

- **Answer first, ask afterwards:** the model is now told to answer directly and keep its questions for the two
  follow-ups. Not added for greetings. On the 102 benchmark inquiries:
  - answers that only asked questions back: 20 → 8;
  - expected concepts: 79% → 85%;
  - echo, language and invented-price counts: unchanged.

  The model (Qwen2.5 1.5B) is unchanged. SmolLM3 3B answered Portuguese and Spanish best (96% concepts), but took
  about twice as long on the test machine.
- **Append-only conversation memory:** the conversation in the prompt only grows at the end. Older exchanges are
  dropped in blocks, and their facts are kept. Before, the start of the prompt changed every turn, and the engine
  re-read the whole conversation. Prompt tokens re-read per turn, P50 over 34 turns: English 520 → 130, Portuguese
  581 → 184, Spanish 586 → 181. In Text mode, F8 → first text went from 11.1 s to 4.6–5.3 s.

### Fixed

- **Engine loop could stop:** an OperationCanceledException from one message ended the engine's loop silently, and
  every later message was ignored (seen in Text mode after 8 turns). Only shutdown ends the loop now.
- **Invented prices while streaming:** an invented amount now abandons the draft as soon as it appears.
- **Greeting left unanswered:** "Sure, I can hear you." was rejected as a copy of the format example. The check
  now compares content words only.
- **Answers in the wrong language:** 8 of 68 Portuguese and Spanish questions were answered in English, because the
  language detector could not classify short turns ("Você assina contrato de confidencialidade?"). The detector now
  knows more marker words and accents. The language is also named right after the customer's words, and an English
  answer to a Portuguese or Spanish question is abandoned after 8 words and regenerated once. Measured: 94/102 →
  102/102 answers in the customer's language.
- **Invented prices:** an answer that quotes a price or rate found nowhere in the profile, reference material or
  conversation (seen: "$50 a $75 por hora") is regenerated once.
- **Generic openers** such as "Great question!" or "Gracias por la pregunta," are removed from the start of the answer
  while it streams, at no extra cost.
- **Runaway answers:** the answer grammar now limits the punctuation inside a word. In 0.4 a "word" such as
  `Maps,IFTTT,IFTTT,…` (no spaces) escaped the word limit, so an answer could run to the token cap.

- **The GPU (Vulkan) engine is now used when GPU layers are set.** Before, the CPU engine bundled with the app was
  always chosen, even when the Vulkan engine had been downloaded.

See docs/v0.5.0-PLAN.md for the work planned for this version.

## 0.4.0 (2026-12-02)

Zero-cost speed release. Everything runs on your computer for free, and every number was measured on the 6-vCPU,
no-GPU development VPS (see DEVELOPMENT_STATUS.md and docs/HARDWARE.md). No paid API was called during
development.

### Added

- **Three free operating modes** (Settings → Assistant): Maximum Speed, Balanced (default) and Maximum Quality.
  - All three are local, with no cloud dependency.
  - Settings from earlier versions are kept as **Custom** until a mode is chosen.
- **Per-turn timeline.** Exact timestamps of every step:
  - first customer audio;
  - first partial transcript;
  - intent detected;
  - each transcript revision;
  - draft start, first token, cancellation and completion;
  - F8 and the first rendered answer.

  It explains, per turn, why an answer was or was not ready at F8.
- **Echo guard.** An "answer" that only repeats the customer's words counts as unusable and is regenerated once. It
  is never shown as a prepared answer.
- **Optional speculative decoding** (a draft model setting), off by default. On the test VPS it gave no measurable
  gain.
- **Benchmarks:**
  - 102 customer inquiries (34 each in English, Portuguese and Spanish: short, long, technical, corrections,
    interruptions, incomplete sentences);
  - 34 spoken English turns for the end-to-end test;
  - interleaved raw-throughput runs;
  - a v0.3.0 baseline reproduced from the v0.3.0 tag itself.

### Changed

- **Compact answer format for the local engine:**
  - one line, "answer - question? - question?", enforced by a grammar;
  - output dropped from about 95 to about 56 tokens per answer (P50), and the complete answer arrived in about half
    the time;
  - the grammar bounds each part by word count, so the two follow-up questions are never cut off.
- **Default model file:** Qwen2.5 1.5B Q4_0 instead of Q4_K_M. llama.cpp repacks Q4_0 for AVX2, which made it about
  17% faster here (median of five interleaved rounds).
- **Answer length:** short answers by default (1–2 sentences for simple questions), with output budgets of 110–600
  tokens depending on the question and mode.
- **Prompt:** the rule against repeating the customer now also appears at the end of every request, where small models
  attend most. Echoes fell from 27/102 to 8/102.

### Measured but not adopted

- **Qwen2.5 0.5B and Qwen3 0.6B:** about twice as fast, but they failed the quality benchmark (too many echoes,
  wrong-language answers, missing concepts).
- **Qwen3 1.7B:** not better than Qwen2.5 1.5B on the 102 inquiries.
- **Granite 4.0 1B:** slowest of the candidates.
- **Character-length grammar bounds:** sampling became 5–8 times slower.
- **Multi-line answer format:** the model kept appending questions until the token limit.
- **Reserving CPU cores for speech:** slower in v0.3 tests.
- **GPU (CUDA/Vulkan):** cannot be tested; there is no GPU on the development VPS.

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
