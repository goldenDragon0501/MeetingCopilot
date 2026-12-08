# Development status

Last updated: 2026-12-08 · version 0.4.0 released (branch `main`); 0.5.0 and 0.5.1 test prereleases; 0.5.2–0.5.3 in development, **paused, incomplete** (branch `dev/v0.5.0`)

This file separates measured results from estimates. Nothing here is claimed beyond what was run. All raw outputs
are in `docs/benchmarks/` (files named `2026-12-02-v0.4-*`). The hardware is described in
[docs/HARDWARE.md](docs/HARDWARE.md).

**Cost: $0.** No paid API (OpenAI, Anthropic, Deepgram) was called for 0.4.0, and the stored credentials were not
used. Every mode runs locally for free.

## Paused 2026-12-08: where the work stands (INCOMPLETE)

Work is paused at the user's request. Branch `dev/v0.5.0`; `main` untouched; nothing released. Resume from here.

### Completed (committed on `dev/v0.5.0`)

- **0.5.2, echo correction** (`cd04b03`): live and final responses no longer repeat the customer. A streaming guard
  checks every live update (`EchoGuard.ValidateAnswer`), the prompt handles statements, earlier answers are not
  reused, and the Clear button has its own column. Details: the 0.5.2 section below and in `CHANGELOG.md`.
- **0.5.3, rolling live drafts** (`93806d6`): live answers while the customer is still speaking
  (`PredictionSettings.RollingLiveDrafts`, `PredictiveEngine.MarkCustomerVoice`). Measured: 30-second monologue,
  live answer 25 s before the end; statements shorter than ~8 s still get no live answer before they stop on the VPS.
- **0.5.3 standalone single-file executable** (`0c9c8db`), design and full report in `docs/STANDALONE.md`:
  - `build\publish-standalone.ps1` builds `artifacts\AIVoiceCopilot-0.5.3-standalone\AIVoiceCopilot.exe`
    (2,055,625,460 bytes, SHA-256 `f3b4ece8f428986a02da261e4038d0d505b9f83da58561125700e0819182ecd7`; not in git).
  - It embeds the .NET runtime, speech libraries, the llama.cpp CPU and Vulkan engines and the default models
    (Qwen2.5 1.5B Q4_0, Nemotron, Zipformer, Whisper Base). `EmbeddedPayload` unpacks them on first launch into
    `%LOCALAPPDATA%\AIVoiceCopilot\builtin\<id>` behind a progress window.
  - Tested on the VPS with the developer's models, engines and settings hidden, no .NET on the path and internet
    requests blocked: spoken Voice Call session, F8, two follow-ups, Clear, settings after restart all passed, with
    no non-loopback connection.
- Tests: 271 passing (`dotnet test tests/AIVoiceCopilot.Tests`).

### Outstanding

1. **Clean-PC test of the standalone exe (not done; required before calling it self-contained).** Copy only
   `AIVoiceCopilot.exe` to a Windows 10/11 PC that never had the app, .NET or the models (ideally the i5-10400 target),
   disconnect the network, and run checks 1–17 in `docs/STANDALONE.md`.
2. **Microphone input**: untested (the VPS has no microphone).
3. **Intel UHD 630 / Vulkan**: untested (no GPU on the VPS). Set Settings → AI → GPU layers > 0 on the target PC.
4. **Latency on the target PC**: the 1–3 s target is not met on the VPS (F8 → complete answer P50 9.9 s on a quiet
   run, 14.6 s under load). Measure on the i5-10400, CPU and Vulkan.
5. **First launch UX**: ~17 s with no window while Windows Defender scans the new 2 GB file (cannot be shown by the
   app). Code signing would reduce SmartScreen warnings; not done.
6. **Answer depth** with the 1.5B model is shallow for statements (e.g. "That makes sense."), and follow-ups can drift
   to an earlier topic. Not addressed.
7. **Portuguese and Spanish** spoken tests: text-only so far (no pt/es voices on the VPS).
8. The standalone exe was last launched from `artifacts\` on 2026-12-08 and the launch was interrupted; its
   incomplete unpack folder was removed. The next launch unpacks again (normal first-launch behaviour).

### How to resume

- Build: `powershell -ExecutionPolicy Bypass -File build\publish-standalone.ps1` (needs the default models in
  `%LOCALAPPDATA%\AIVoiceCopilot\models`, the Vulkan engine in `…\engine\llama-vulkan`, .NET 10 SDK; ~70 s).
- Real-app benchmark: `AIVoiceCopilot.exe --bench-callmode VoiceCall --player <LiveBench.exe> --data <clips> --out <file> --screenshots <dir>`
  (clips: `%LOCALAPPDATA%\AIVoiceCopilot\validation-statements\data`).
- Self-render check (Clear, zoom, F8 visibility): `AIVoiceCopilot.exe --snapshot <dir>`.

## Version 0.5.2 (development, branch `dev/v0.5.0`; not released, not production-ready)

Correction of responses that repeated the customer. Details and measurements: CHANGELOG 0.5.2.

Real app, Voice Call, real capture and speech recognition, Qwen2.5 1.5B, 6 spoken English statements including a
30-second monologue about subtitle translation, no profile, F8 1 s after the customer stopped. This server (6 shared
cores, 5.65 busy during the run), not the target PC
(`docs/benchmarks/2026-12-04-v0.5.2-voicecall-statements.txt`, screenshots in `docs/screenshots/v0.5.2/`):

| Measure | Result |
|---|---|
| Live updates that repeated or spoke as the customer | 0 of 419 (revealed: 0) |
| Final response shown before F8 | never (6/6 hidden) |
| Published answers with an answer and exactly two follow-ups | 6/6 |
| Customer speech end → first live AI text | P50 5.4 s, P90 5.8 s (max 14.5 s) |
| Live text while the customer was still speaking | 0/6 turns |
| F8 → first visible answer text | P50 4.3 s, P90 4.7 s (max 13.3 s, a regenerated answer) |
| F8 → complete answer with both follow-ups | P50 8.7 s, P90 12.9 s |

The 1–3 s target for the first live response is **not met** on this server. Speech recognition (about 2 cores) and the
model (about 2.4 cores) share 6 cores that other software also uses, and the engine cannot cancel a request while it
reads the prompt, so a restarted draft waits for the previous one. A 6-second hold on restarts was tried and reverted
(no live text during speech either, and more outdated drafts at F8). Measure on the target PC before changing more.

Remaining limitations:

- Answers to statements are relevant but often shallow ("That makes sense." plus a question); one of six was only
  "That makes sense.". That is the 1.5B model; SmolLM3 3B answered Portuguese and Spanish better in 0.5.1's comparison.
- Follow-up questions can drift back to an earlier topic of the call (a video editor was asked how many videos they
  translate). The guard checks the spoken answer, not the topic of the follow-ups.
- The guard removes sentences; it cannot make a weak answer better. When nothing useful is left it regenerates once
  (about 4–17 s more on this server).
- Portuguese and Spanish statements were tested as text only (no Portuguese or Spanish voices on this server).
- In the bench runner, the call-mode list in the header shows "Video call" while the session runs as Voice call (the
  runner sets the mode directly); the app's own selection is not affected.

## Version 0.5.1 (test prerelease, branch `dev/v0.5.0`; not production-ready)

0.5.1 packages every 0.5 improvement through commit c9c7a09 (described under 0.5.0 below), plus the following.

**No new speed benchmarks were run.** The development VPS was overloaded, and the next decisions will be based on the
target computer (i5-10400, 32 GB, UHD 630): see [docs/TARGET-PC-SETUP.md](docs/TARGET-PC-SETUP.md).

**Budget promises.** The 0.5 quality run had a Portuguese answer promising that the customer's 25,000 reais was
enough. A quick functional check (the 6 budget questions, en/pt/es, twice, Qwen2.5 1.5B, prompt instruction only)
showed the instruction alone is not enough: 5 of the 6 answers to "is it realistic / dá pra fazer?" still judged the
budget:

- "within a budget of five thousand dollars";
- "com o orçamento de vinte e cinco mil reais, podemos desenvolver…";
- "Sí, es realista";
- "un buen margen".

So 0.5.1 adds a guard:

- **While streaming:** an answer that says the budget is enough is abandoned and regenerated once, with an explicit
  note.
- **If the retry still does it:** that sentence is removed, and a neutral "depends on the scope" sentence is used if
  nothing else is left.
- **Tests:** the exact answers above are unit tests (all caught), along with hedged and question forms that must
  not be caught. Not measured end to end in the app.

**Configuration utility** (`tools/configuration-utility`). It uses the app's real prompts, grammar and quality
scoring to compare:

- Qwen2.5 1.5B and SmolLM3 3B;
- CPU thread counts;
- the Vulkan engine.

It then recommends a configuration, and `-Apply` writes it to the settings. Functional checks on the VPS:

- **Full flow:** 1 thread setting, 1 round, 2 quality questions. Engine start, LiveBench runs, parsing, stage 2
  table and recommendation all worked. The Vulkan path correctly reported no usable device.
- **`-Apply` on a copy of a real settings file:** only the intended field changed, and a backup was written.

These are not benchmark results.

**Tests:** 221 automated tests pass (the 197 of 0.5.0 + 24 for the budget guard). One older speech-session
timing test (`Falling_behind_skips_live_passes_but_keeps_the_final`) failed once while the VPS was loaded, then passed
3 runs in a row.

## Version 0.5.0 (in development, branch `dev/v0.5.0`)

Measured on 2026-12-03 and 2026-12-04 on the same VPS. Raw files are named `docs/benchmarks/2026-12-0[34]-v0.5-*`. Cost $0; no paid
API was called. **Not production-ready:** real customer calls and response time on a real PC are still unverified
(see [docs/REAL-CALL-VALIDATION.md](docs/REAL-CALL-VALIDATION.md)). 197 automated tests pass.

### Changes and their measured effect

**Prompt order** (`…-prompt-order-ab.txt`). The instructions now come before the customer's words.

- **Method:** all 102 inquiries (en/pt/es); each answered with both orders back to back, alternating which went
  first; growing-turn pattern (a draft of 70% of the words, then the full turn).

| | 0.4 order | 0.5 order |
|---|---|---|
| Prompt tokens re-read on restart (P50) | 80 | **29** |
| First token (P50) | 1,153 ms | **599 ms** |
| Complete answer (P50) | 5.8 s | 5.6 s |
| Valid / echoed / customer's language / concepts | 100 / 7 / 85 / 78% | 101 / **3** / **89** / 77% |

**Answer grammar** (`…-grammar-ab.txt`). Punctuation inside a word is now bounded.

- **Bug fixed:** the 0.4 grammar let `Maps,IFTTT,IFTTT,…` escape the word limit, and one answer in the order A/B
  ran for 33 s.
- **Method:** 30 inquiries (10 per language), interleaved the same way.
- **Result:** same speed (14 tok/s P50 for both), 30/30 valid for both, no answer hit the token cap.

**Example-copy guard.** In the first call-mode smoke test, a draft started on "How much would a simple…" published
the system prompt's hosting example. Such answers are now abandoned after 8 words, while still streaming, and
regenerated. Unit-tested.

**Idle CPU.** The meters run only during a session, and the two endless animations are capped at 10 fps. Measured
with a fresh copy of each version side by side for 40 s:

- CPU: 0.206 → **0.148** cores;
- RAM: 223 → **129** MB.

**GPU engine.** A downloaded Vulkan engine is now used when GPU layers > 0. In 0.4 the bundled CPU engine always won.
Unit-tested; not measured, because there is no GPU here.

### Four call modes in the real app (`…-callmode-r1-*.txt`, `…-callmode-r2-*.txt`)

**Method:**

- `AIVoiceCopilot.exe --bench-callmode <mode>` runs the real app: real capture, speech recognition, drafting and UI.
- The LiveBench player plays the same 34 spoken English inquiries through the playback device ("Jump Desktop Virtual
  Speaker"). In Video Call it also shows a video window; in Text mode it posts each inquiry as a typed message at the
  moment the speech would end.
- Identical questions, identical model (Qwen2.5 1.5B Q4_0), identical settings (Balanced) in every mode.
- F8 is pressed 1 s after each turn's speech ends. The turns form one continuous conversation, 9 s apart.
- Two rounds, each running all modes back to back. Round 2 also ran Voice Call at below-normal engine priority in
  the same session.

**Round 2** (2026-12-03/04, engine at normal priority unless noted; P50, with P90 in brackets):

| | Text | Voice Call | Voice Call, below-normal engine | Audio Only | Video Call |
|---|---|---|---|---|---|
| Speech onset → first customer transcription | – ¹ | 0.94 s (1.43) | 0.86 s (1.41) | 0.85 s (1.13) | 1.24 s (2.01) |
| Customer stops → final transcript | – | 2.45 s (5.94) | **1.19 s** (1.99) | 2.73 s (5.97) | 4.27 s (6.56) |
| Customer stops → first live AI text | 10.5 s | 6.0 s | 8.2 s | 8.6 s | 10.0 s |
| Customer stops → first useful live sentence | 12.4 s | 8.3 s | 10.0 s | 9.0 s | 11.9 s |
| Live sentence ready before the customer stopped | 0/34 | 0/34 | 0/34 | 0/34 | 0/34 |
| **F8 → publication** (final panel updates) | 0 ms (10) | 1 ms (37) | 0 ms (12) | 1 ms (23) | 0 ms (15) |
| F8 → first visible answer text | 9.4 s | 6.9 s | 7.2 s | 7.2 s | 9.9 s |
| F8 → complete spoken answer | 20.2 s | 11.6 s | 11.6 s | 12.4 s | 16.2 s |
| F8 → complete with both follow-ups | 22.8 s | 12.7 s | 12.8 s | 13.7 s | 17.7 s |
| Customer's last words in the transcript at F8 | 34/34 | 15/34 | **31/34** | 15/34 | 8/34 |
| Valid answers (answer + exactly 2 follow-ups) | 34/34 | 34/34 | 34/34 | 34/34 | 33/34 |
| Answers built on an incomplete transcript | 0 | 15 | **2** | 14 | 23 |
| App CPU (cores) | 0.08 | 1.30 | 1.22 | 1.27 | 1.09 |
| Model engine CPU (cores) | 2.02 | 2.78 | 2.70 | 2.79 | 2.41 |
| Whole machine CPU (of 6) | 5.33 | 5.77 | 5.72 | 5.77 | 5.96 |
| App RAM (peak) | 164 MB | 926 MB | 924 MB | 926 MB | 926 MB |
| Model engine RAM | 1.94 GB | 1.94 GB | 1.95 GB | 1.94 GB | 1.80 GB |

¹ Text mode has no speech recognition; the message appears when it is posted.

**Round 1** (2026-12-03, normal priority; its live-text metrics counted earlier turns' drafts and are omitted):

| | Text | Voice Call | Audio Only | Video Call |
|---|---|---|---|---|
| Speech onset → first customer transcription | – | 1.14 s | 1.16 s | 1.12 s |
| Customer stops → final transcript | – | 3.63 s | 3.25 s | 3.81 s |
| F8 → publication | 0–2 ms | 0–2 ms | 0–2 ms | 0–2 ms |
| F8 → complete spoken answer | 9.2 s | 11.1 s | 17.6 s | 13.7 s |
| F8 → complete with both follow-ups | 10.5 s | 12.0 s | 18.5 s | 14.4 s |
| Customer's last words in the transcript at F8 | 34/34 | 9/34 | 10/34 | 8/34 |
| Valid answers | 34/34 | 34/34 | 33/34 | 33/34 |
| Answers built on an incomplete transcript | 0 | 18 | 21 | 22 |
| Whole machine CPU (of 6) | 4.61 | 5.84 | 5.88 | 5.91 |
| App RAM (peak) | 164 MB | 923 MB | 923 MB | 925 MB |

How to read these numbers:

- **The machine was saturated.** Other software (remote-desktop tools, browsers, an editor) used about 3–4 of the
  6 cores before the app started; during every run the whole machine sat at 5.3–6.0 cores. Absolute times are far
  slower than they would be on a dedicated PC.
- **Publication is instant.** F8 → publication is 0–1 ms (P50) in every mode, at most 45 ms. All remaining delay
  after F8 is the model generating on a starved CPU.
- **Mode ranking is not stable.** Audio Only was the slowest call mode in round 1 (17.6 s) and nearly the fastest in
  round 2 (12.4 s); Text was the fastest in round 1 (9.2 s) and the slowest in round 2 (20.2 s). Host noise is larger
  than the differences between modes, so no mode is claimed faster than another. Consistent across both rounds:
  Video Call has the slowest final transcript and the fewest complete transcripts at F8.
- **Engine priority, decided.** Same session, same mode: below-normal priority completed answers just as fast
  (11.6 s vs 11.6 s) and had the customer's last words at F8 in 31/34 turns instead of 15/34, with 2 answers built on
  a half-heard question instead of 15. The two earlier below-normal runs showed the same transcript gain (30/34,
  28/34). **Below-normal is now the default** (Settings → AI → Engine priority; see the priority runs below). The
  round tables above were run before that change, at normal priority.
- **No live answer was ready before the customer stopped speaking** in any mode. Under this load the model needs
  6–12 s after the customer stops to produce its first useful sentence, so F8 one second later always finds the
  answer still generating.

### Previous response and Clear conversation (unit-tested and verified in the window)

- **New question, new answer only on F8.** When a new inquiry starts, the published answer moves to a muted
  "PREVIOUS RESPONSE" caption and stays readable. The new answer is prepared automatically but appears only on F8;
  the previous one is never presented as the answer to the new question. Late words of the same question keep the
  published answer.
- **Clear conversation** removes the transcript, live draft, final answer, previous answer, follow-ups and stored
  session at once, cancels any running generation, and keeps the session running.
- **Speech right after Clear counts at once.** Each speaker's audio position is recorded at Clear (the audio
  sequence boundary), and the conversation generation ID is incremented. Speech recognition restarts exactly at the
  boundary and tags its output with the new generation, so the first words after Clear are accepted mid-sentence
  instead of waiting for the next complete sentence. Results of older audio (old generation, starting before the
  boundary) are discarded.
- **Window check** (`--snapshot`, `docs/screenshots/v0.5/`): the live draft shows before F8 with the final hidden;
  F8 shows the answer with exactly 2 follow-ups; a new question keeps the old answer as Previous; Clear during
  generation empties everything and nothing reappears 2.5 s later.

### Response quality on the 102 inquiries (`…-llm-quality-*.txt`)

**Method:**

- `LiveBench llm --set full`: 34 inquiries each in English, Portuguese and Spanish.
- Categories: short, long, technical, corrections, interruptions, incomplete sentences, budget, timeline, concerns,
  greetings.
- Real inference with the app's engine arguments and model (Qwen2.5 1.5B Q4_0, one slot, 4096 context) and the app's
  exact prompts. Every answer is printed in the raw files for human review.
- This measures the model's raw output. The app's guards (echo, example copy, wrong language, invented price) run on
  top of it and are unit-tested, not counted here.
- `…-rescored.txt`: the same answers re-scored for language, echoes and generic openers with the corrected scorer
  (`LiveBench rescore-lang`).

| | First run (0.5 prompt) | **Language fix (shipped)** | Different format example (rejected) |
|---|---|---|---|
| Valid (answer + exactly two follow-ups) | 102/102 | **102/102** | 102/102 |
| Answered in the customer's language | 94/102 | **102/102** | 102/102 |
| Only repeats the customer (echo) | 0 | 3 | 6 |
| Generic opener ("Great question!") | 1 | 1 | 2 |
| Invented price or deadline | 1 | 2 | 2 |
| Claims experience or past clients not in the profile | 0 | 0 | 0 |
| Expected concepts mentioned | 79% | 81% | 83% |
| Follow-ups about the turn | 78 | 84 | 77 |
| Spoken answer length (P50 / P95) | 20 / 42 words | 19 / 45 words | – |
| First token (P50) | 1.5 s | 1.5 s | 1.6 s |
| First spoken sentence (P50) | 4.3 s | 4.8 s | 4.6 s |
| Answer complete (P50 / P95) | 8.4 / 15.0 s | 9.0 / 14.5 s | 8.8 / 15.5 s |
| Answer and both follow-ups complete (P50) | 10.7 s | 11.8 s | 11.2 s |

The engine generated at only 6–7 tokens/s during these runs; the same model measured 12 tok/s in 0.4. The machine
was loaded by other software, so the times are slower than the 0.4 tables.

**What was found and fixed:**

- **Wrong language (8 answers).** All 8 English answers to Portuguese or Spanish questions came from turns the
  language detector could not classify ("Você assina contrato de confidencialidade?"), so the prompt named no
  language at all. Fixes:
  - the detector knows more marker words and accents. It now classifies all 102 turns and their 50% and 70%
    prefixes (`LiveBench langcheck`: 306/306, was 259); held-out sentences are unit-tested;
  - the language is named again right after the customer's words, where a small model looks (a few tokens);
  - a streaming guard abandons an English answer to a Portuguese or Spanish turn after 8 words and regenerates it
    once.
- **Invented prices.** "Mi tarifa por hora está en el rango de $50 a $75" and "a simple landing page for around
  $150". The prompt already forbids this. The app now regenerates once any answer that quotes an amount found
  nowhere in the profile, reference material or conversation.
- **Generic openers.** "Great question!" and "Gracias por la pregunta," are removed from the start of the answer as
  it streams. No regeneration, so no delay.
- **Echoes.** The model repeated the customer in 3 of 102 answers. The existing echo guard regenerates these, so
  they are never shown as a prepared answer.
- **Scorer bug.** The benchmark's own language scorer called short Spanish answers Portuguese on ties. It now uses
  distinctive spelling; the earlier "92/102" was really 94.

**Rejected change.** Replacing the prompt's format example ("Sure, I can take care of hosting…") removed the
repeated "Sure, I can…" opener: 27 of 34 English answers start with it, 2 after the change. But echoes doubled, and
the new runs repeated "The last agency we hired missed every deadline…" word for word in all three languages, so
the original example stays.

**Still weak:**

- **Spanish and Portuguese technical answers** often ask a clarifying question instead of answering. For example,
  the Kubernetes restarts question got only "¿podrías proporcionar más detalles…?". This is a limit of the 1.5B
  model, seen in every run.
  - **Reduced by the direct-answer rule** (see the investigation below): answers that only ask back 20/102 → 8/102.
- **"Sure, I can…"** opens most English answers. It is natural, but repetitive.

### Deployment and performance investigation (2026-12-04)

All runs on the same shared VPS (6 vCPU, no GPU). Other software on it used **2.3–4.8 cores of the 6** during the
runs (measured by the benchmark itself, "background CPU"). That load changed between runs more than any setting
did, so every comparison below names the background load next to it. 20-turn runs (the first 20 of the 34 English
spoken inquiries), Qwen2.5 1.5B Q4_0, F8 1 s after the customer stops.

**Why Text mode was slower than Voice Call.** The 0.4 conversation layout put the remembered facts first, then a
sliding summary, then a sliding window of recent turns, and trimmed the front when it grew too long. Every new turn
changed the start of the prompt, so the engine's prompt cache was lost from there on and the whole conversation was
re-read. Text mode pays that entire cost after the message is posted; Voice Call hides part of it in drafts made
while the customer is still talking.

- **Fix:** the conversation is now an append-only log ("Customer: …", "You (suggested): …"). When it grows past 12
  exchanges, the oldest half is dropped in one block and replaced by the facts from those turns. The prompt start
  changes only at those rare points. The 0.4 layout is kept for benchmarks (`--legacy-memory`).
- **Prompt tokens re-read per turn** (`…-prefix-reuse.txt`):
  - **Method:** deterministic, `LiveBench prefix-reuse`; tokens estimated as characters ÷ 4; 34-turn
    conversation; P50.
  - **Result:** English 520 → **130**, Portuguese 581 → **184**, Spanish 586 → **181**. Over the 34 English turns,
    15,923 → 6,681 tokens.
- **Text mode in the app** (`…-text-layout-*.txt`, normal priority, P50):

| | 0.4 layout (run 2) | Append-only (run 1) | Append-only (run 2) |
|---|---|---|---|
| Prompt tokens not in the cache | 426 | 109 | 121 |
| Prompt processing | 11.8 s | 4.3 s | 5.3 s |
| F8 → first visible text | 11.1 s | 5.3 s | 4.6 s |
| F8 → complete spoken answer | 22.6 s | 30.5 s | 20.3 s |
| Background CPU (other software) | 3.49 cores | 4.79 cores | – |

  Prompt processing and first text clearly improved. Completion time did not improve reliably, because after the
  first token it depends on generation speed, i.e. on how much CPU the engine got (2.07 cores in the 0.4 run, 1.01
  in append-only run 1).
- **Engine loop bug found and fixed:** in 0.4 layout run 1, after turn en08 no later Text message was processed. An
  OperationCanceledException from one handler ended the engine's message loop silently. Only the engine's own
  shutdown now ends the loop; any other error is reported as a notice and the loop continues.

**Latency stages** (new per-turn `stages:` line and "Stages of the published answer" section in every call-mode
report). Medians across the runs below:

| Stage | Voice Call | Text |
|---|---|---|
| Dispatch (draft created → request sent) | 0 ms | 0 ms |
| Waiting before the engine starts the request | 1.6–7.3 s | 0 ms |
| Prompt tokens not cached / prompt processing | 36–97 tokens / 0.9–4.2 s | 121 tokens / 2.6–4.7 s |
| Generation speed | 3–9 tok/s | 4–10 tok/s |
| First token → first spoken sentence | 1.0–3.0 s | 1.2–3.3 s |
| Follow-up questions (after the answer, same request) | 2.6–8.2 s | 2.7–6.2 s |
| Regenerations (price, echo, language) | 0–5 per 20 turns, 2–47 s each | 1–2 per 20 turns, 3–12 s each |

- **The Voice Call waiting time** comes from llama-server, not from the app (`…-cancel-during-prompt.txt`).
  Cancelling a request while it generates frees the engine within ~150 ms. Cancelling it while the engine is still
  reading its prompt does not: the next request waited 17.9–21.7 s for a cancelled 900-word prompt to be read to
  the end. In Voice Call, 1.1–1.6 drafts per turn were superseded, all before their first sentence, so the next
  draft often waited for the old prompt. Most of that reading is the shared conversation prefix the next draft needs
  anyway, so it is not all lost. Not changed in this round.

**Why no live answer was ready before the customer stopped.**

- **Drafting starts early:** the first draft started 1.5–3.2 s after speech onset (P50), 2.2–3.8 s before the
  customer stopped.
- **Under this load, the first useful sentence takes longer than the turn lasts:**
  - prompt processing: 0.9–4.2 s;
  - waiting for a superseded draft: 1.6–7.3 s;
  - first sentence: 1.0–3.0 s at 3–9 tok/s.
- **Restarts:** 1.1–1.6 restarts per turn, all before the first sentence. Each one is a change of meaning, which
  is already the only restart trigger (`SemanticRestart`).
- **Result:** 0/20 turns had a live sentence before speech end in every run at normal or below-normal priority. The
  exception was the above-normal run: 5/20, see below.

**Engine priority** is now a setting (Settings → AI → Engine priority: Normal, BelowNormal (default), Low,
AboveNormal; `--engine-priority` in the benchmark). Voice Call and Text, 20 turns each (`…-priority-*.txt`):

| Run | Background CPU | Engine CPU | Gen. speed | Last words at F8 | Valid | F8 → complete with follow-ups (P50 / P90) |
|---|---|---|---|---|---|---|
| Voice, below-normal 1 | 2.26 | 2.07 | 9 tok/s | 8/20 | 20/20 | 10.7 s / 17.5 s |
| Voice, normal 2 | 2.77 | 1.88 | 6 tok/s | 5/20 | 20/20 | 15.3 s / 25.0 s |
| Voice, normal 1 | 3.30 | 1.66 | 5 tok/s | 0/20 | 18/20 | 18.5 s / 25.9 s |
| Voice, below-normal 2 | 3.99 | 1.05 | 3 tok/s | 0/20 | 17/20 (2 unfinished) | 22.3 s / 47.6 s |
| Voice, above-normal | 2.39 | 2.18 | 9 tok/s | 4/20 | **15/20** | 1.4 s / 6.7 s ¹ |
| Text, below-normal | 2.71 | 1.91 | 10 tok/s | 20/20 | 20/20 | 7.3 s / 13.2 s |
| Text, normal | 4.11 | 1.37 | 4 tok/s | 20/20 | 20/20 | 16.7 s / 24.9 s |

¹ Not a real gain. At above-normal the engine took CPU from speech recognition: the end of turn was not detected
for several turns, which ran together (en08–en10 became one transcript, "Do you work with" was published as a
question). F8 often published a draft of an earlier, merged turn. 5 of 20 published answers were cut off.

- **Background load predicts the result; priority does not.** Ordered by background CPU, the times rise steadily
  whatever the priority. The whole machine was at 5.5–6.0 of 6 cores in every run, so the engine received what the
  other software left. At similar load (2.3 vs 2.8 cores), below-normal was not slower than normal (10.7 s vs
  15.3 s).
- **Under heavy load (4 cores of background), below-normal got the engine 1.05 cores.** 2 of 20 answers did not
  finish, and F8 → complete was 22.3 s. Normal priority under similar load (Text normal, 4.1 cores) gave 1.37
  cores.
- **Decision:** below-normal stays the default. It protects speech recognition and the meeting software. Normal is
  one click away for a PC that is heavily loaded by other programs. AboveNormal is offered but not recommended:
  measured, it breaks turn detection on a busy 6-core machine.

**Guards** (unit-tested; counted in the runs above):

- **Fabricated prices:** now also caught while streaming, and abandoned at the first invented amount instead of
  after the whole answer.
- **Example copy:** checks only content words. "Sure, I can hear you." was being rejected twice, leaving a greeting
  unanswered.
- **Echo and language:** guards unchanged.

**Hardware benchmark utility** (`tools/hardware-benchmark`, released as an asset of the v0.5.0 prerelease):

- compares the CPU engine with the Vulkan engine on the same model, alternating their order;
- downloads the Vulkan build that matches the installed engine, checked against the GitHub SHA-256;
- recommends the GPU only if it completes answers at least 10% faster than the CPU.

On this VPS (`-Vulkan force`), no Vulkan device was found and it fell back to CPU: 1.6 tok/s at 85–96% background
load. **The Intel UHD 630 has not been measured;** do not assume it is faster.

**Validation kit** (`tools/validation-kit`). It runs the whole installed app in every call mode with the 34 spoken
questions on the target PC (Windows voices, played through the speakers) and writes one summary. It is free, local
and leaves the settings unchanged.

- **Tested end to end on this VPS with the released 0.5.0 build** (`-Turns 2`):
  - Text: 2/2 valid, F8 → complete answer 6.8 s and 20.1 s;
  - Voice Call: both questions transcribed and answered, 2/2 valid.
- **Speech:** generating the 34 spoken questions with the Windows voices took about a minute.
- **Packaging:** `artifacts\AIVoiceCopilot-validation-kit-0.5.0.zip` (65 MB, self-contained test player), SHA-256
  `53e49b8b3cdf3f498e8fa5f556bf4baf684904f9896ecfb536cbf8dc8158aa29`.

**Portuguese and Spanish answer quality: model comparison** (`…-models-pt-es-*.txt`):

- **Method:** the 25 Portuguese and Spanish technical, long and concern inquiries; each model with the same prompts,
  grammar and engine; one after another on the loaded VPS.
- **Timing:** timings depend on the load at the time; read them as relative sizes only.

| Model (all free, Q4) | Size | Concepts | Only asks back | Customer's language | Echo | Invented prices | Words (P50) | Complete response (P50) |
|---|---|---|---|---|---|---|---|---|
| Qwen2.5 1.5B (current) | 1.0 GB | 77% | 9/25 | 25/25 | 1 | 0 | 19 | 8.7 s |
| Qwen2.5 1.5B + direct-answer rule | 1.0 GB | 81% | 3/25 | 25/25 | 0 | 0 | 22 | 5.7 s |
| Gemma 3 1B | 0.7 GB | 54% | 10/25 | **18/25** | 1 | 0 | 10 | 6.1 s |
| Llama 3.2 3B | 1.9 GB | 85% | 1/25 | 25/25 | 0 | 0 | 25 | 16.0 s |
| SmolLM3 3B | 1.9 GB | **96%** | 0/25 | 25/25 | 0 | 0 | 40 | 18.3 s |
| Gemma 3 4B | 2.4 GB | 83% | 1/25 | 25/25 | 0 | 0 | 29 | 32.3 s |

- **Model decision: the model is not replaced.** SmolLM3 3B gives clearly the best Portuguese and Spanish answers. On
  this VPS, though, it took about 2× as long to a complete response, with answers twice as long. Llama 3.2 3B and
  Gemma 3 4B are slower without being better than SmolLM3. Gemma 3 1B answered 7 of 25 in the wrong language.
- **Candidate for the target PC:** SmolLM3 3B. Its speed there must be measured with the hardware benchmark before
  it can be offered.

**Direct-answer rule, now on.** One instruction line, not added for greetings: "Answer it directly first: give a
recommendation, an explanation or a clear yes or no. Keep your questions for the two follow-ups."

- **Method:** confirmed on all 102 inquiries (en/pt/es), back to back with and without the rule
  (`…-llm-quality-full-direct-rule.txt`, `…-full-no-direct-rule.txt`).

| | Without | With the rule |
|---|---|---|
| Expected concepts | 123/155 (79%) | **131/155 (85%)** |
| Answers that only ask questions back | 20 | **8** |
| Customer's language | 101/102 | 102/102 |
| Valid / echo / invented prices / invented experience | 102 / 2 / 2 / 0 | 102 / 2 / 2 / 0 |
| Follow-ups related to the turn | 74 | 84 |
| Spoken answer length (P50) | 18 words | 19 words |
| Complete response (P50 / P95) | 6.8 s / 12.2 s | 11.5 s / 72.0 s |

  The slower times of the rule's run most likely come from the host, not from the rule:
  - the answers had the same length (one instruction line adds about 25 prompt tokens, cached after the first turn);
  - generation speed itself dropped (7 vs 10 tok/s P50);
  - the P95 of 72 s matches the heavy background load seen in other runs.

  An interleaved timing run on a quiet PC would confirm this.
- **Invented commitments: 2 with the rule, 2 without.** This benchmark measures the model alone, without the app's
  price guard.
  - **"How much would a simple landing page cost?"** Both versions named an amount ("$1,000 to $2,000" and
    "starts at $500"). In the app, the guard catches both and regenerates, because the amount appears nowhere in
    the profile or the conversation.
  - **Without the rule:** "$50 per hour", which the guard also catches.
  - **With the rule:** a Portuguese answer repeated the customer's own budget (25,000 reais) and promised it was
    enough. The guard does not catch this: the amount came from the customer.

### Build and tests (0.5.0 development build)

- 197 automated tests pass (`dotnet test tests\AIVoiceCopilot.Tests -c Release`).
- `build\publish.ps1` → `artifacts\AIVoiceCopilot-0.5.0-win-x64.zip` (91.9 MB, self-contained, with llama.cpp), SHA-256
  `5871721c070eec5360dc079d27ce87a36eafebce668b0d7faa364d53aecb8ff2`.
- The packaged `AIVoiceCopilot.exe --snapshot` run passed the same window checks as the development build.

### Not measured

- **Real customer calls** (Zoom, Teams, Meet, WhatsApp with a real person) and a real PC. See
  [docs/REAL-CALL-VALIDATION.md](docs/REAL-CALL-VALIDATION.md).
- **Integrated GPU:** there is no GPU here.
- **Portuguese and Spanish spoken end to end:** the call-mode benchmark uses the English spoken set. Portuguese and
  Spanish are covered by the text-level quality benchmark above.

### Unresolved

- **Latency targets.** Not met on this VPS: first words < 1 s and complete < 3 s after F8 were missed in every mode.
  No live sentence was ready before the customer stopped at normal or below-normal priority. On this machine that
  is a CPU limit: with 2–4 of 6 cores used by other software, the engine gets 1–2 cores. The target PC
  (i5-10400, 12 threads) has not been measured; use the validation kit and the hardware benchmark there.
- **A superseded draft still occupies the engine** until its prompt is read (llama-server cannot cancel prompt
  processing). Measured, not changed.
- **Not production-ready.** Real calls and the target PC are unmeasured.
- **Earlier topics leak into answers.** In a continuous conversation, answers sometimes drift toward earlier topics.
  For a 1.5B model the conversation history in the prompt carries too much weight.
- **Idle memory growth.** A 0.4 instance left open about 10 hours, with no session, had grown to 1.7 GB (fresh:
  223 MB). The cause was not found without a memory profiler.
- **Still open from the plan:**
  - progressive spoken-answer publication beyond the existing streaming at F8;
  - starting the final draft at end of speech.

## Version 0.4.0

### Test conditions (read this first)

- **Machine:** a 6-vCPU AMD EPYC KVM virtual machine (AVX2, no AVX-512), 12 GB RAM, **no GPU**.
- **Shared host:** before our processes start, Windows already reports 29–46% CPU load. During runs it often reports
  100% while our processes use only about 5 cores, which indicates the hypervisor is not delivering all of the
  VM's CPU time.
- **Consequences for the numbers:**
  - the same configuration gave 15 and 5.5 tokens/s minutes apart;
  - end-to-end P50s for the same code differed up to 2× between rounds.
- **How this was handled:**
  - raw throughput was interleaved over 5 rounds, and medians are reported;
  - quality runs were done back to back;
  - every end-to-end configuration was run twice, and both rounds are reported.

  Compare configurations within a round, not absolute values across rounds.

### 1. Local inference

**Raw generation speed** (`llama-bench`, 6 threads, 64-token generation; median of 5 interleaved rounds):

| Model | Q4_0 | Q4_K_M | Q5_K_M |
|---|---|---|---|
| Qwen2.5 0.5B | 21.6 tok/s | 14.6 | – |
| Qwen3 0.6B | – | 16.8 | – |
| Qwen3 1.7B | 13.2 | 9.4 | – |
| Qwen2.5 1.5B | **12.0** | 10.3 | 10.9 |
| Granite 4.0 1B | 8.8 | – | – |

Other findings:

- **Q4_0 is faster.** llama.cpp repacks Q4_0 for AVX2, which made it 17–48% faster than Q4_K_M here.
- **Threads.** 6 threads beat 3 and 4 for every model (Qwen2.5 1.5B: 15.1, 11.3 and 8.9 tok/s in a quieter
  moment). In 0.3, reserving 2 cores for speech made the end-to-end pipeline slower.
- **CPU backend.** llama.cpp selects its AVX2 `haswell` build automatically. There is no faster native build for
  this CPU.
- **GPU (CUDA, Vulkan, hybrid).** Not testable: there is no GPU. No claim is made.
- **Speculative decoding** (Qwen2.5 0.5B Q4_0 drafting for 1.5B Q4_0, 12 turns, alternating twice): complete P50
  9.3 / 11.6 s with the draft model against 10.3 / 8.1 s without it. **No measurable gain** under this load, so it
  is off by default (the setting is `EngineDraftModelFile`).
- **Prompt caching.** About 595 of 640 prompt tokens are reused per request. The model stays loaded for the whole
  session, with one slot.
- **Grammar cost.** The one-line grammar costs nothing measurable. Bounding word length in the grammar cut speed to
  1.3–2 tok/s, so only word counts are bounded.

**Answer quality** on the 102 inquiries (34 each in English, Portuguese and Spanish: short, long, technical,
corrections, interruptions, incomplete sentences, budget, timeline, concerns, greetings):

| Configuration | Valid (answer + 2 questions) | Echoes | Expected concepts | Follow-ups about the turn | Customer's language | Output tokens P50 / P95 | Complete P50 / P95 |
|---|---|---|---|---|---|---|---|
| v0.3.0 (Qwen2.5 1.5B Q4_K_M, v0.3 prompt), run 1 (summary only; its raw file was overwritten by run 2) | 102 | 3 | 79% | 88 | 87 | 90 / 138 | 9.5 / 19.0 s |
| v0.3.0, run 2 | 102 | – | 87% | 92 | 87 | 95 / 141 | 12.9 / 49.3 s |
| **v0.4 Qwen2.5 1.5B Q4_0** (default) | **102** | 8 | 80% | 75 | 83 | **56 / 102** | **6.7 / 11.7 s** |
| v0.4 Qwen3 1.7B Q4_0 | 101 | 7 | 75% | 58 | 79 | 48 / 70 | 6.8 / 10.6 s |
| v0.4 Qwen3 0.6B Q4_K_M | 99 | 24 | 75% | 48 | 86 | 46 / 93 | 5.1 / 12.0 s |
| v0.4 Qwen2.5 0.5B Q4_0 | 95 | 14 | 59% | 61 | 64 | 65 / 150 | 4.4 / 10.4 s |

What the metrics mean, and what they show:

- **Concepts and follow-ups** are automatic proxies: the share of expected topics mentioned, and follow-ups that
  share a content word with the turn. Every answer is printed in the raw files for human review.
- **Noise.** The same v0.3.0 configuration scored 79% and 87% in two runs, so differences of a few points are noise.
- **Echo** means the answer only repeats the customer's words. In the app, the echo guard regenerates such answers,
  so they are never shown as prepared.
- **The 0.5B and 0.6B models fail on quality:** too many echoes, wrong-language answers and missing concepts. No mode
  uses them.
- **Qwen3 1.7B was not better** than Qwen2.5 1.5B.
- **The default stays Qwen2.5 1.5B, as the Q4_0 file.** Its answers are about 40% shorter. They cover about the same
  concepts, but fewer follow-ups are tied to the turn (75 vs about 90). That is the measured price of shorter
  answers; Maximum Quality uses longer answers.

**Format work.** Measured on Qwen2.5 1.5B:

- With the tagged format, about 18 of the roughly 95 output tokens per answer are tags.
- Multi-line compact formats made the model keep appending " - question" items until the 150-token limit.
- The final one-line format, with word-count bounds, stops naturally at 46–65 tokens.

### 2. Speech recognition

The 0.3 speech benchmarks still apply (Nemotron, Zipformer, Whisper on 34 identical clips; see the 0.3.0 section
below). In 0.4:

- **Language routing.** "Fastest" picks Zipformer for English and Nemotron for other languages. "Auto" picks Nemotron.
- **Early-turn restarts fixed.** While the last word of an interim was still being recognised ("ba" → "bay"), the
  draft restarted about every 300 ms. Completed words and rewrites of fewer than 6 content words no longer trigger
  a restart. Drafts per turn fell from 4.0 to 3.2 (Maximum Speed) and from 3.9 to 3.0 (Balanced).
- **No new speech models were added.** The free streaming models available for Portuguese and Spanish are limited to
  Nemotron (0.3 research).

### 3. End to end: 34 spoken English turns, real time, F8 one second after the customer stops

Each configuration ran twice. Within a round the three ran back to back under the same host conditions.

| Measure (P50 unless noted) | v0.3.0 (its own code) | v0.4 Balanced | v0.4 Maximum Speed |
|---|---|---|---|
| First partial transcript after speech starts | 1.63 / 1.16 s | 1.43 / 0.87 s | **0.71 / 0.69 s** |
| Final transcript after the customer stops | 5.40 / 2.30 s | 6.73 / 1.95 s | **0.76 / 0.76 s** |
| F8 → first visible answer text | 7.05 / 2.58 s | 7.80 / **1.95 s** | 2.63 / 2.31 s |
| F8 → complete answer | 20.1 / 10.0 s | 15.6 / **6.0 s** | 9.7 / 9.7 s |
| F8 → complete answer, P95 | 44.4 / 25.6 s | 23.6 / **12.7 s** | 23.5 / 17.3 s |
| Complete answer ready at F8 | 0 / 0 of 34 | 0 / 0 | 0 / 0 |
| Published answers missing the customer's last words | 31 / 17 | 30 / 6 | **0 / 2** |
| Concepts in the published answers | 37% / 54% | 48% / 60% | **75% / 67%** |
| Valid answers (answer + 2 questions) | 33 / 32 | 33 / 34 | **34 / 34** |
| Drafts per turn | 3.9 / 3.8 | 3.9 / 3.0 | 4.0 / 3.2 |
| Unnecessary cancellations | 0 / 0 | 0 / 0 | 1 / 1 |
| CPU (pipeline + model), cores | 3.4 / 3.7 | 3.3 / 4.5 | 3.1 / 3.2 |
| RAM (app / engine) | 819 MB / 1.8 GB | 818 MB / 1.9 GB | **214 MB** / 1.9 GB |

Round 1 is before the early-restart fix, round 2 after it.

**Why no complete answer was ready at F8.** The timeline of every turn (in the raw files) gives the same reason.
The meaning of a multi-sentence turn changes until its last sentence. For example, "Or is there something better to
try first?" starts the final draft only when that sentence is spoken. On this VPS the model then needs:

- about 2–4 s to the first token;
- 6–11 s in total for a 55-token answer, at 5–10 tokens/s depending on host load.

With F8 one second after the customer stops, the answer is always still streaming. Measured from the moment the
customer stops, the complete current answer was ready at P50 6.1 s (Balanced, round 2) and 10.2 s (Maximum Speed,
round 2).

### 4. Acceptance targets

| Target | Result on this VPS | Status |
|---|---|---|
| Prepared F8 publication < 50 ms | Buffer reveal P50 2.3 µs, engine P50 48 µs (micro-benchmark) | **Met** when an answer is prepared |
| First useful answer text < 1 s after F8 | Best P50 1.95 s (Balanced, round 2) | **Not met** |
| Complete ordinary answer < 3 s | Best P50 6.0 s | **Not met** |
| Prepared answer available at F8 ≥ 90% | 0% with F8 at +1 s | **Not met** |
| Valid structured answers 100% | 102/102 (quality set); 34/34 end to end in round 2 | **Met** for the default model |
| Outdated answers published = 0 | No stale draft was ever published (rejected at F8). However, 2–6 of 34 answers in round 2 lacked words that the recogniser delivered after F8. | **Met** for drafts; transcript lag remains |
| Paid API consumption = 0 | $0 | **Met** |

**Bottleneck.** The bottleneck is local generation speed on this CPU: about 5–12 tokens/s for the smallest model that
passes the quality test, with host CPU steal on top. A complete 55-token answer within 3 s needs about 25–30
tokens/s.

**Estimates, not measured:** a dedicated modern 8-core desktop CPU (AVX-512 or a newer AVX2 core, no other tenants),
or any Vulkan or CUDA GPU, would likely reach that. On this VPS the best free configuration is:

- **Balanced** for multilingual calls;
- **Maximum Speed** for English-only calls, which had the most consistent latency, the fewest late transcripts and
  the most accurate published answers.

### 5. Operating modes (all free, all local)

| Mode | Speech | Model | Answer length |
|---|---|---|---|
| Maximum Speed | Fastest for the language: Zipformer for English, otherwise Nemotron | Qwen2.5 1.5B Q4_0 | Short (1–2 sentences, 110/170 max tokens) |
| **Balanced** (default for new installs) | Nemotron (most accurate; English, Spanish, Portuguese) | Qwen2.5 1.5B Q4_0 | Adaptive (150/240) |
| Maximum Quality | Nemotron | Qwen2.5 1.5B Q4_0 | Detailed for complex questions (up to 360) |

- **Model choice per mode.** Smaller models failed the quality benchmark, so Maximum Speed uses the same model as
  Balanced. Qwen3 1.7B was not better, so Maximum Quality also uses the same model, with longer answers. On stronger
  hardware, Qwen3 4B can be selected manually (not benchmarked).
- **Default.** Balanced is the default because it is the only preset that transcribes all three languages accurately.
  For English-only calls on a similar CPU, choose Maximum Speed.
- **Existing settings** are migrated as Custom and keep every value.

### 6. Requirements preserved

- **Tests:** all 116 tests from 0.3.0 still pass; 134 in total.
- **Interface:** the dark navy and cyan three-column layout is unchanged; the only addition is the mode selector in
  Settings.
- **Behaviour:**
  - customer-only transcript;
  - hidden response buffer and F8 publication, with F8 still a publication event;
  - exactly two follow-up questions, enforced by the grammar plus validation;
  - stale-draft rejection;
  - duplicate prevention;
  - consent and privacy controls.
- **Cloud integrations** remain optional, off by default, and unused.

### 7. Not verified in 0.4.0, and why

1. **Live meeting audio, a microphone, and the meeting apps** (Google Meet, Workana, Discord, Telegram). There are
   none on this VPS. Every speech result comes from files played through the app's session code at real-time
   speed.
2. **Portuguese and Spanish end to end from audio.** Windows here has English voices only. Portuguese and Spanish
   are covered by the 102-inquiry text benchmark and by the 0.3 recorded-speech benchmark (MLS).
3. **GPU acceleration.** There is no GPU.
4. **P99 latency.** Reported only for the 102-sample quality runs. The end-to-end runs have 34 samples per round.

### Build and tests

- `dotnet build`: 0 errors, 0 warnings.
- `dotnet test`: **134 passed, 0 failed**, including the 116 from 0.3.0. The 18 new tests cover:
  - the compact format and its grammar;
  - output budgets;
  - the timeline;
  - the echo guard and regeneration;
  - early-revision restarts;
  - operating modes;
  - speculative-decoding arguments;
  - the settings migration.

---

## Version 0.3.0 results (kept for comparison)


### Test environment

- Windows Server 2025 Datacenter, x64, 6 logical CPUs (AVX2, no AVX-512), 12 GB RAM, no GPU.
- Shared machine: remote-desktop tools run at the same time and use CPU. **Run-to-run variation is large.** The
  same end-to-end configuration measured a complete-answer P50 of 11 s in one run and 22 s in another. Only
  differences that repeat across runs are treated as results.
- One audio endpoint (virtual speaker), no microphone, no meeting apps, no real call.
- .NET SDK 10.0.404. Microsoft Visual C++ runtime **14.44**.

### 1. Runtime environment

| Item | Finding |
|---|---|
| Visual C++ runtime | **14.44.35211** (`C:\Windows\System32\msvcp140.dll`, dated 2025-06). The 0.2.0 notes said 14.34; that reading was wrong. No other copy of `msvcp140.dll` is on the search path. The runtime is not a problem. |
| Bundled llama.cpp engine (b12918) | **Runs.** It loaded Qwen2.5 1.5B Q4_K_M in about 11 s, and real inference was executed (below). The 0.2.0 blocker was the automation policy here, not the runtime. |
| LLamaSharp crash in 0.2.0 | Not explained by the runtime, after all. It is irrelevant now: the app uses the external engine process. |

### 2. Speech recognition, identical audio for every provider

**Test set** (`LiveBench fetch-stt`), 34 clips in total:

- LibriSpeech test-clean (English);
- Multilingual LibriSpeech test (Spanish, Portuguese): 8 clips each, from several speakers;
- 10 English text-to-speech sentences with 26 technical terms.

Each clip has 0.5 s of silence before and 1.2 s after.

**Method.** Local providers run under a simulated real-time clock: the measured CPU time of every 20 ms chunk gives
the timestamps a live run would have. Deepgram ran in real time.

| Provider | WER en | WER es | WER pt | Technical: WER / terms | First partial P50 / P95 | Final after speech end P50 / P95 | Real-time factor | CPU (cores) | Peak RAM |
|---|---|---|---|---|---|---|---|---|---|
| Whisper Base, 0.2.0 timings | 33.8%¹ | 14.8% | 15.9% | 7.0% / 24 of 26 | 1.31 / 7.94 s | 2.16 / 7.97 s | 0.95 | 2.4 | 231 MB |
| Whisper Base, 0.3 timings + loop fix | 8.1% | 15.6% | 15.5% | 7.0% / 24 of 26 | 0.94 / 2.77 s | 1.46 / 3.14 s | 0.91 | 2.5 | 228 MB |
| **Sherpa Nemotron 3.5 multilingual** (default) | 5.1% | 13.2% | 10.9% | 7.0% / 21 of 26 | 1.06 / 1.69 s | 1.01 / 1.48 s | 0.72 | 2.9 | 803 MB |
| Sherpa Zipformer English | **3.0%** | – | – | 35.1% / 14 of 26 | **0.66 s** / max 1.29 s | **0.61 s** / max 0.87 s | **0.20** | **0.95** | 195 MB |
| Sherpa Zipformer English + hotwords | 3.5% | – | – | 30.7% / 15 of 26 | 0.66 s | 0.65 s | 0.24 | 1.15 | 195 MB |
| Deepgram Flux (cloud) | 4.5% | **4.1%** | **9.5%** | 12.3% / 21 of 26 | **0.59 / 1.32 s** | 1.05 / 2.13 s | – | ~0 | 67 MB |

¹ Inflated by a Whisper repetition loop: one clip came back as the same sentence four times. The loop also stalled
recognition for 15–20 s. It is fixed in 0.3 (token cap plus repeat collapse).

**Notes on the WER figures:**

- Numbers written as digits ("27, 1837") count as errors against spelled-out references, which affects Whisper and
  Deepgram most.
- The P95 values are from 34 clips; P99 needs more samples and is not reported.

**Reading:**

- Zipformer is the fastest and most accurate on clean English read speech, but it fails on technical and
  conversational speech, and has no punctuation. In the end-to-end test below it heard "cuba garnets" for
  Kubernetes, and "ride now" and "loggan".
- Hotword boosting (token-level, UTF-8 file) runs, but improved recognition of technical terms by only 1 of 26.
- Nemotron is accurate in all three languages, keeps punctuation (question marks feed turn detection) and recognises
  technical terms well. It costs about 3 cores.
- **Default:** Sherpa with "auto", which picks Nemotron for every language, then Zipformer for English if Nemotron
  is not installed, then Whisper.
- Deepgram Flux is the most accurate for Spanish and Portuguese with the fastest partials. It is cloud and
  proprietary, so it stays optional.

### 3. Local language model (real inference)

**Method.** `LiveBench llm` sends the app's own prompts, through the app's own client and parser, to the bundled
llama.cpp server:

- 12 customer turns (6 English, 3 Portuguese, 3 Spanish; technical, estimate, budget, concern and greeting), each
  run twice, so 24 samples per model;
- the cache was warm, and CPU only.

| Model, configuration | Valid (answer + exactly 2 questions) | Customer's language | Expected concepts | First token P50 / P95 | Answer visible P50 | Complete P50 / P95 | Speed |
|---|---|---|---|---|---|---|---|
| Qwen2.5 1.5B, 0.2 prompt | 8/24 | 9/24 | 64% | 0.97 / 2.00 s | 1.08 s | 11.1 / 35.8 s | 8 tok/s |
| **Qwen2.5 1.5B, 0.3 prompt + grammar** (default) | **24/24** | **24/24** | 77% | 1.13 / 1.54 s | 1.49 s | 12.2 / **19.0 s** | 9 tok/s |
| Qwen2.5 0.5B, 0.3 | 20/24 | 24/24 | 68% | 0.79 / 2.03 s | 1.05 s | 6.4 / 39.8 s | 17 tok/s |
| Qwen3 1.7B, 0.3 (run 1) | 24/24 | 22/24 | 84% | 1.16 / 1.95 s | 1.45 s | 12.1 / 21.5 s | 8 tok/s |
| Qwen3 1.7B, 0.3 + native-openings fix (run 2) | 24/24 | 23/24 | 77% | 1.56 / 3.05 s | 1.94 s | 15.4 / 27.6 s | 6 tok/s |

**What the 0.2 prompt got wrong:**

- The model often copied the format placeholder ("spoken answer") verbatim.
- It answered Spanish and Portuguese customers in English.

The fixes were a concrete example of the format, a GBNF grammar that only allows the three-tag format, and naming
the detected language in the instructions.

**Decision:** keep **Qwen2.5 1.5B** as the default.

- 0.5B is twice as fast, but produced fewer valid answers and fewer relevant concepts, so the default was not
  downgraded.
- Qwen3 1.7B was not consistently better across two runs. It is offered as an alternative.

**Other measurements:**

- Engine threads: 4 threads gave 10–11 tok/s and 6 threads 9–14 tok/s (noise). Thread count is not the lever on this
  CPU.
- Prompt cache: 642 of 684 prompt tokens are reused between requests. A live-draft refresh of the same turn reused
  656 of 691, with the first token at 0.64 s.
- RAM: engine working set 1.3–1.8 GB (1.5B), 0.6 GB (0.5B), 2.1–2.3 GB (Qwen3 1.7B).
- Invented price or deadline commitments, as detected by the automatic check: 0/24 for every model. Manual reading
  still found soft commitments, for example "the timeline would be two weeks" from Qwen2.5 1.5B in Portuguese.
- The model now stays loaded for the whole session, with a single slot (`-np 1`) so the prompt prefix is always
  reused.
- **Not measured:** GPU acceleration (there is no GPU), and other quantizations (only Q4_K_M was tested).

### 4. End-to-end, before vs after (real time)

**Method.** `LiveBench e2e`:

- 6 realistic multi-sentence customer turns (synthesised; elaboration, a correction, a late question);
- each is played into the pipeline at real speed, then speech → engine → real Qwen2.5 1.5B;
- **F8 is pressed 1 s after the customer stops talking**;
- before = the 0.2.0 logic (fixed 1.8 s refresh, 7 start words, 650 ms silence) with Whisper and no grammar.

6 samples per configuration, so only P50 and the maximum are shown.

| Measurement | Before (0.2.0 logic + Whisper) | After + Whisper | After + Nemotron | After + Zipformer |
|---|---|---|---|---|
| Audio start → first partial transcript | 1.01 s (max 1.51) | 1.01 s (max 6.10) | 0.90 s (max 1.44) | **0.63 s** (max 0.95) |
| Speech end → final transcript | 1.94 s (max 7.04) | 2.58 s (max 4.70) | 1.72 s (max 2.07) | **0.64 s** (max 0.71) |
| AI time to first token | 1.18 s | 1.71 s | 2.85 s | 1.47 s |
| AI complete response | 10.9 s | 22.2 s² | 12.0 s | 8.4 s |
| F8 → first visible answer text | 0.55 s | 1.20 s | 2.26 s | **0.51 s** |
| F8 → complete answer | 9.8 s | 18.9 s² | 10.8 s | **7.0 s** |
| Prepared answer ready at F8 | 0/6 (5 streaming, 1 generated) | 0/6 (6 streaming) | 0/6 (6 streaming) | 0/6 (6 streaming) |
| Drafts per turn | 7.8 | 4.8 | 5.8 | 6.7 |
| Unnecessary cancellations³ | 1 of 35 | 0 of 19 | 0 of 29 | 0 of 34 |
| Outdated answer published⁴ | 1 | 4 | 0 | 0 |
| Valid answers (answer + 2 questions) | **3/6** | **6/6** | **6/6** | **6/6** |
| CPU: pipeline / model (cores) | 0.92 / 3.35 | 0.60 / 2.06 | 2.02 / 2.22 | 1.22 / 3.21 |
| RAM: app / engine | 244 MB / 1.3 GB | 240 MB / 1.2 GB | 818 MB / 1.3 GB | 214 MB / 1.3 GB |

² That run coincided with heavy background load. The same model's complete time was 8–12 s in the other runs.

³ A cancelled draft whose basis would still have matched the final meaning of the turn.

⁴ The published answer's basis differs in meaning from the final transcript. This happens when the final
transcript arrives after F8 (Whisper is still recognising 1 s after the customer stops). F8 publishes what has been
heard so far. Because F8 no longer ends the turn, the late words prepare an updated answer for the next F8.

**Reading:**

- **Correctness improved clearly:** 6/6 valid answers instead of 3/6, and no unnecessary cancellations.
- **Speed is bounded by the local model on this CPU:** a full answer is about 80–110 tokens at about 9 tok/s.
  - "Prepared and complete at F8" never happened when F8 was pressed 1 s after the customer stopped, in either
    version.
  - F8 always shows a streaming answer. Its first words appear in 0.5–2.3 s.
- Zipformer gives the fastest pipeline (0.5 s to first answer text, 0.64 s final transcript) but the worst
  transcripts.
- Nemotron gives the best transcripts. Its extra CPU delays the model's first token by about 1–1.5 s on 6 vCPUs.
- Reserving cores (model 4 threads, speech 2) **made both slower** (F8 to first text 2.9 s and 1.4 s), so it was
  reverted.
- **Estimate, not measured:** on an 8+ core CPU or with a GPU, Nemotron's cost should matter less and the answer
  should complete in 2–4 s.

### 5. Timing changes and their measured effect

| Setting | 0.2.0 | 0.3 | Effect measured |
|---|---|---|---|
| Request debounce | 250 ms | 100 ms | Part of the engine logic; not isolated |
| Words before a live draft | 7 | Adaptive: 4 for a question, request, concern or signal; 7 otherwise | Unit-tested; drafts per turn 7.8 → 4.8–6.7 |
| End-of-utterance silence | 650 ms fixed | Adaptive 300–650 ms | Final transcript P50 2.16 → 1.46 s (Whisper); 1.0 s (Nemotron); 0.6 s (Zipformer) |
| Draft refresh while talking | Every 1.8 s, fixed | Semantic: only when the meaning changes; 150 ms guard | Unnecessary cancellations 1 of 35 → 0 |
| Final rewrite | 400 ms rate limit | Immediate when the meaning changed (150 ms guard) | – |
| F8 | Ended the customer's turn | Publication only; the turn continues | Unit-tested (`F8_is_a_publication_event_not_a_turn_boundary`) |
| Audio processing | Whisper re-recognises the whole utterance | Streaming: each 20 ms chunk decoded once | Real-time factor 0.91 → 0.72 (Nemotron) / 0.20 (Zipformer) |

All of these timings are in Settings (Speech and Assistant tabs).

### 6. Requirements preserved

- **Transcript:** customer-only by default. The microphone is used for context and turn-taking; **Show me** makes it
  visible.
- **Answers:** one spoken answer and exactly two follow-up questions, enforced by the grammar plus validation.
- **Hidden buffer and F8:** the response buffer stays hidden, and F8 publishes manually.
- **Calling platforms:** works with any app through WASAPI process loopback.
- **Look:** dark navy and cyan, three columns, restored from 0.1.0 styling with the 0.2 layout.
- **Consent and privacy:**
  - the consent dialog and LIVE indicator are unchanged;
  - cloud providers are off by default and labelled as such;
  - keys are stored in Windows Credential Manager.

### Build and tests

- `dotnet build AIVoiceCopilot.sln`: 0 errors, 0 warnings.
- `dotnet test`: **116 passed, 0 failed** (90 in 0.2.0). The 26 new tests cover:
  - semantic restart and elaboration;
  - adaptive start words and adaptive silence;
  - F8 as a publication event;
  - stale rejection with metrics;
  - streaming decode-once;
  - language detection and the prompt;
  - the grammar;
  - Flux parsing and its URI;
  - hotword tokenisation;
  - Whisper repetition collapse;
  - settings migration v2→v3.
- The packaged exe self-test (`--selftest-speech`, Nemotron) transcribed "Thanks for joining", "We need a dashboard
  that shows real time sales data" and "How long would it take to build the first version". It missed the short
  opening "Hi."
  - Model load took 8.0 s; the app now loads the model off the UI thread.
  - Recognition took 13.0 s for 9.5 s of audio, fed as fast as possible on the loaded machine.
- Offline micro-benchmark:
  - F8 reveal of a prepared response: P50 2.3 µs, P95 9.2 µs, P99 56 µs;
  - F8 command to content visible: P50 48 µs.

### Not verified, and why

1. **Live meeting audio and a microphone:** there was no call and no microphone. Every speech result above comes
   from files played through the same session code.
2. **Human conversational speech in Spanish and Portuguese:** the test set is read speech (MLS). English
   conversational turns were synthesised voices.
3. **GPU (Vulkan engine):** there is no GPU.
4. **Deepgram Flux in the app UI:** the session and parser are unit-tested, and Flux was benchmarked with the
   stored key, but not exercised from the running app.
5. **Cloud AI provider:** the routing is implemented and builds, but no cloud call was made (no key configured).
6. **P99 latencies:** not enough samples (fewer than 100) in any real benchmark.

### How to reproduce

```powershell
dotnet build tools\AIVoiceCopilot.LiveBench -c Release -o artifacts\livebench
artifacts\livebench\AIVoiceCopilot.LiveBench.exe fetch-stt --data artifacts\sttdata --per-lang 8      # + --tts <dir>
artifacts\livebench\AIVoiceCopilot.LiveBench.exe stt --provider sherpa:<model folder> --data artifacts\sttdata
artifacts\livebench\AIVoiceCopilot.LiveBench.exe llm --url http://127.0.0.1:<port>/v1/ --model <name> --pid <engine pid>
artifacts\livebench\AIVoiceCopilot.LiveBench.exe e2e --config before|after --provider sherpa:<model> --data artifacts\sttdata --url ... --pid ...
```

The text-to-speech scripts that generate the technical sentences and the multi-sentence turns are described in
`docs/benchmarks/README.md`.
