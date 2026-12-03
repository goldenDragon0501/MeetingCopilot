# Development status

Last updated: 2026-12-03 · version 0.4.0 released, 0.5.0 in development

This file separates measured results from estimates. Nothing here is claimed beyond what was run. All raw outputs
are in `docs/benchmarks/` (files named `2026-12-02-v0.4-*`). The hardware is described in
[docs/HARDWARE.md](docs/HARDWARE.md).

**Cost: $0.** No paid API (OpenAI, Anthropic, Deepgram) was called for 0.4.0, and the stored credentials were not
used. Every mode runs locally for free.

## Version 0.5.0 (in development, branch `dev/v0.5.0`)

Measured on 2026-12-03 on the same VPS. Raw files are named `docs/benchmarks/2026-12-03-v0.5-*`. Cost $0; no paid
API was called. **Not production-ready:** real customer calls and response time on a real PC are still unverified
(see [docs/REAL-CALL-VALIDATION.md](docs/REAL-CALL-VALIDATION.md)). 156 automated tests pass.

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

### Call modes in the real app (`…-callmode-*.txt`)

**Method:**

- `AIVoiceCopilot.exe --bench-callmode` runs the real app: real capture, speech recognition, drafting and UI.
- The LiveBench player plays the 34 spoken English inquiries through the playback device.
- F8 is sent to the engine 1 s after each turn's speech ends.
- The turns form one continuous conversation, with a 9 s pause between turns.
- Settings: Balanced (Nemotron, Qwen2.5 1.5B Q4_0).

| | Text | Voice Call, normal priority | Voice Call, below-normal priority (2 runs) |
|---|---|---|---|
| Customer stops → final transcript (P50) | – | 3.1 s | 1.4 / 1.5 s |
| Customer's last words in the transcript at F8 | 34/34 | 12/34 | 30/34, 28/34 |
| F8 → first answer words (P50) | 7.8 s | 5.7 s | 9.5 / 10.5 s |
| F8 → complete answer (P50) | 14.0 s | 13.1 s | 15.6 / 17.5 s |
| Valid answers | 34/34 | 33/34 | 34/34, 34/34 |
| Answers built on an incomplete transcript | 0 | 17 | 2, 6 |
| Whole-machine CPU (of 6 cores) | 5.26 | 5.87 | 5.76 / 5.81 |

How to read these numbers:

- **Load.** The machine was close to saturated in every run. Other software used 3–3.6 cores before the app
  started, so the absolute times are far slower than on a dedicated PC.
- **Engine priority.**
  - **Below normal:** speech recognition keeps up. The transcript is complete at F8 2.5 times as often, and far
    fewer answers rest on half-heard questions.
  - **Normal:** answers appear sooner, but in half the turns they answered a question the app had not finished
    hearing.
  - **Status:** only one normal-priority run completed, so the setting (`EngineBelowNormalPriority`) stays off by
    default until a repeat confirms it.
- **Text mode.** Removing speech recognition entirely did not make answers faster under this load: generation is the
  bottleneck.

### Not measured

- **Audio Only and Video Call.** The playback device this VPS has (the remote-desktop virtual speaker) disappeared
  during the runs: "element not found", then "access denied". These two modes are implemented and unit-tested, but
  not benchmarked. The harness is ready: `--bench-callmode AudioOnly|VideoCall`.
- **Integrated GPU:** there is no GPU here.

### Unresolved

- **Latency targets.** Not met on this VPS: first words < 1 s and complete < 3 s were missed in every mode.
- **Earlier topics leak into answers.** In a continuous conversation, answers drift toward earlier topics. For
  example, "Can you start next week?" got an answer about the landing-page price from two turns earlier. The
  conversation history in the prompt carries too much weight for a 1.5B model.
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
