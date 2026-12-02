# Development status

Last updated: 2026-12-02 · version 0.2.0

This file separates three things:

- what is **implemented and verified on this machine**;
- what is **implemented but not verified**;
- what is **not done**.

Nothing here is claimed beyond what was run.

## Test environment

- Windows Server 2025 Datacenter, x64, 6 logical CPUs (AVX2, no AVX-512), 12 GB RAM, no GPU, 1280×800 remote session.
- One audio endpoint ("Jump Desktop Virtual Speaker"). No microphone.
- .NET SDK 10.0.404. Built with the `dotnet` CLI.
- Microsoft Visual C++ runtime **14.34** (older than the 14.40 that current llama.cpp builds need; see below).
- No meeting applications installed (Chrome only).

## What changed in 0.2.0

| Request | Status |
|---|---|
| Transcript as continuous sentences, not split by timestamps | **Done, verified** (UI snapshots, `TranscriptFlow` tests). Paragraphs per speaker; one time label per paragraph. |
| Newest text stays visible when the transcript overflows | **Done.** Auto-follow with *Jump to live* after scrolling up. Verified in snapshots with short transcripts; long scrolling was not exercised with real speech. |
| Host speech on the opposite side | **Done, verified in simulation** (customer left, you right). Live microphone transcription was not tested: there is no microphone on this machine. |
| Responses generated in real time while the customer speaks; draft uses half of the area; F8 reveals the final answer below | **Done, verified** with the offline mock (engine tests, UI simulation). Not verified with a real local model (see the open items). |
| Formal yet conversational tone; natural follow-up questions | **Done** in the system prompt and the offline mock. Real model output was not observed. |
| Interface reflects real-time understanding | **Done, verified:** live headline, focus sentence, signal chips, key terms and an end-of-turn meter. |
| Open models only; 100% open-source components | **Done.** Deepgram, Anthropic and the OpenAI cloud defaults were removed. Whisper (MIT) and Qwen (Apache 2.0) run through whisper.cpp and llama.cpp (MIT). The project is MIT-licensed. See THIRD-PARTY-NOTICES.md. |
| Adjustable font sizes | **Done:** window-wide text scale plus per-panel sizes for the answer, transcript and follow-ups. |
| Host video on the left at half size; follow-up layout adjusted | **Done, verified** in snapshots. Your self-view is a half-width 16:9 tile in a compact card under the customer video, with the follow-up questions below it. |
| Less dark, more artistic interface | **Done, verified** in snapshots: lighter indigo palette, aurora gradients, glass panels, wave lines and sparkles. |

## Build and tests

- `dotnet build AIVoiceCopilot.sln`: 0 errors, 0 warnings.
- `dotnet test`: **90 passed, 0 failed**.

| Area | Tests |
|---|---|
| Transcript store and dedupe | 12 |
| Transcript paragraphs (`TranscriptFlow`) | 2 (same-speaker flow, alternating sides, withdrawn interim) |
| Turn analysis, invalidation, routing | 11 |
| Live understanding | 2 |
| Response parsing and prompt | 7 + 1 (reasoning block stripped) |
| Response buffer | 9 + 1 (live draft streams before reveal; final stays hidden) |
| Predictive engine | 11 + 2 (live draft starts mid-sentence; refresh pacing; F8 never publishes an outdated live draft) |
| Streaming speech segmentation (fake recognizer) | 10 (interims and one final, silence, falling behind, noise, long monologue, annotations, context sizing) |
| **Real Whisper recognition** | 1 (9.5 s text-to-speech clip → exact transcript) |
| Local engine and OpenAI-compatible client | 5 (server arguments, no key sent, thinking disabled, `/no_think` for Qwen3, open-license catalog) |
| Settings migration from 0.1 | 1 |
| Memory, knowledge, metrics, audio math | 8 |
| OpenAI-compatible SSE streaming, SQLite, settings round trip | 5 |
| Real WASAPI on host | 3 |

## Measured

**Speech recognition**: Whisper Base q5_1 on the 6-vCPU test CPU.

| Measurement | Result |
|---|---|
| Model load | 0.4–0.6 s |
| 9.5 s clip, full 30 s encoder window | 4.1–4.8 s |
| 9.5 s clip, encoder context sized to the audio (what the app uses) | 1.9–2.4 s |
| Packaged exe self-test (`--selftest-speech`) | 4 finals, 2.4 s for 9.5 s of audio |

The packaged self-test produced these finals, which are word-for-word the spoken text:

- "Hi."
- "Thanks for joining."
- "We need a dashboard that shows real-time sales data."
- "How long would it take to build the first version?"

Live passes on this CPU cost about 1–2 s each, so the transcript updates about every 1.5–2.5 s while someone talks.
Faster CPUs, or Whisper Tiny, update more often.

**Local pipeline** (offline, from `docs/benchmarks/2026-12-02-benchmarks-v0.2.txt`):

| Measurement | P50 | P95 | P99 |
|---|---|---|---|
| F8 reveal of a prepared response (buffer) | 2.4 µs | 4.7 µs | 17.7 µs |
| F8 command → content visible (engine) | 32 µs | 127 µs | 0.60 ms |
| Final transcript → hidden Ready (mock, no network) | 0.38 ms | 0.97 ms | 2.2 ms |

**UI simulation** (`docs/benchmarks/2026-12-02-ui-simulation-metrics-v0.2.csv`):

- F8 reveal: P50 0.21 ms (two reveals, both buffer hits);
- 10 AI requests and 7 invalidated drafts for the scripted 4-question call (0.1 made 4 and 1). This is the expected
  cost of live drafting, which refreshes the draft while the customer is still talking.

## Not verified, and why

1. **Answers from a real local model.** The llama.cpp path is implemented and unit-tested (server arguments, request
   body, streaming parser, process lifetime code), but no real model answer was observed on this machine, for two
   reasons:
   - An in-process attempt with LLamaSharp (0.25 and 0.30) crashed with an access violation while initialising the
     native library. This matches the known incompatibility between new llama.cpp builds and Visual C++ runtimes
     older than 14.40; this machine has 14.34. The app now detects this and tells the user which update to install.
   - Running the downloaded `llama-server.exe` directly was not permitted by this environment's automation policy,
     and installing Ollama was blocked the same way.

   Therefore the following are **untested**:
   - time to first token, answer quality and tone from Qwen;
   - how often live drafts finish before the next refresh on a CPU.
2. **Live meeting audio.** Whisper was verified on a WAV file, both in-process and in the packaged exe. Capture from
   a real meeting app was not, because there was no call and no audio playing. Microphone transcription was not
   tested because there is no microphone.
3. **Meeting apps and DWM video placement.** These are unchanged from 0.1 and were still not tested with real
   meeting apps.
4. **GPU (Vulkan) engine.** It can be downloaded from Settings, but was not tested because there is no GPU.

## Local Windows validation procedure

On a Windows 10 2004+ or 11 PC with speakers or a headset:

1. Install from the zip and click **Run simulation**. Watch the live draft fill the top half, press F8 for the final
   answer below, and try Ctrl + / Ctrl − for text size.
2. Settings:
   - **Speech** → download Whisper Base;
   - **AI** → download Qwen2.5 1.5B Instruct;
   - if a Visual C++ warning is shown, install the redistributable it links to.
3. Join a test call (for example, a second device in Meet, Zoom or Teams). Link the meeting window, select the
   meeting app under **Audio**, turn on the microphone, and start the AI session.
4. Check:
   - the customer's words flow on the left and yours on the right;
   - the live draft appears while the customer is still talking and updates when they add details;
   - F8 shows the final answer for the full question;
   - the follow-up questions sound natural.
5. Open **Performance details** and record P50/P95/P99 for `stt.final_latency_ms` (recognition time),
   `ai.time_to_first_token_ms`, `ai.complete_ms` and `reveal.f8_latency_ms`.
6. On a slow PC, raise *Live draft refresh* (Settings → Assistant) to 3000 ms, or use Whisper Tiny and Qwen2.5 0.5B.

## Known limitations and open items

1. Whisper is not a streaming model. Interim text is produced by re-recognising the utterance, so live text lags
   about one recognition pass behind speech, and CPU use is high while people talk.
2. Live drafting multiplies model requests. Most are cancelled early, but on a CPU-only PC each refresh still costs
   prompt processing.
3. The reference image mentioned in the original specification was never provided. The look follows the written
   requests.
4. The executable is unsigned, so SmartScreen may warn on first run.
