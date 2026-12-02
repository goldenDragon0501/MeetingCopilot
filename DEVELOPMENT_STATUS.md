# Development status

Last updated: 2026-12-02 · version 0.3.0

This file separates measured results from estimates. Nothing here is claimed beyond what was run. All raw outputs
are in `docs/benchmarks/` (files dated 2026-12-02).

## Test environment

- Windows Server 2025 Datacenter, x64, 6 logical CPUs (AVX2, no AVX-512), 12 GB RAM, no GPU.
- Shared machine: remote-desktop tools run at the same time and use CPU. **Run-to-run variation is large.** The
  same end-to-end configuration measured a complete-answer P50 of 11 s in one run and 22 s in another. Only
  differences that repeat across runs are treated as results.
- One audio endpoint (virtual speaker), no microphone, no meeting apps, no real call.
- .NET SDK 10.0.404. Microsoft Visual C++ runtime **14.44**.

## 1. Runtime environment

| Item | Finding |
|---|---|
| Visual C++ runtime | **14.44.35211** (`C:\Windows\System32\msvcp140.dll`, dated 2025-06). The 0.2.0 notes said 14.34; that reading was wrong. No other copy of `msvcp140.dll` is on the search path. The runtime is not a problem. |
| Bundled llama.cpp engine (b12918) | **Runs.** It loaded Qwen2.5 1.5B Q4_K_M in about 11 s, and real inference was executed (below). The 0.2.0 blocker was the automation policy here, not the runtime. |
| LLamaSharp crash in 0.2.0 | Not explained by the runtime, after all. It is irrelevant now: the app uses the external engine process. |

## 2. Speech recognition, identical audio for every provider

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

## 3. Local language model (real inference)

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

## 4. End-to-end, before vs after (real time)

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

## 5. Timing changes and their measured effect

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

## 6. Requirements preserved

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

## Build and tests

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

## Not verified, and why

1. **Live meeting audio and a microphone:** there was no call and no microphone. Every speech result above comes
   from files played through the same session code.
2. **Human conversational speech in Spanish and Portuguese:** the test set is read speech (MLS). English
   conversational turns were synthesised voices.
3. **GPU (Vulkan engine):** there is no GPU.
4. **Deepgram Flux in the app UI:** the session and parser are unit-tested, and Flux was benchmarked with the
   stored key, but not exercised from the running app.
5. **Cloud AI provider:** the routing is implemented and builds, but no cloud call was made (no key configured).
6. **P99 latencies:** not enough samples (fewer than 100) in any real benchmark.

## How to reproduce

```powershell
dotnet build tools\AIVoiceCopilot.LiveBench -c Release -o artifacts\livebench
artifacts\livebench\AIVoiceCopilot.LiveBench.exe fetch-stt --data artifacts\sttdata --per-lang 8      # + --tts <dir>
artifacts\livebench\AIVoiceCopilot.LiveBench.exe stt --provider sherpa:<model folder> --data artifacts\sttdata
artifacts\livebench\AIVoiceCopilot.LiveBench.exe llm --url http://127.0.0.1:<port>/v1/ --model <name> --pid <engine pid>
artifacts\livebench\AIVoiceCopilot.LiveBench.exe e2e --config before|after --provider sherpa:<model> --data artifacts\sttdata --url ... --pid ...
```

The text-to-speech scripts that generate the technical sentences and the multi-sentence turns are described in
`docs/benchmarks/README.md`.
