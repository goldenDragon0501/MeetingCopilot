# Development status

Last updated: 2026-12-02 · version 0.1.0

This file distinguishes what has been **implemented and verified on this machine** from what has been
**implemented but not verified**, and what is **not done**. Nothing here is claimed beyond what was run.

## Test environment

- Windows Server 2025 Datacenter, x64, 6 logical CPUs, 1280×800 remote desktop session.
- One audio endpoint: "Jump Desktop Virtual Speaker". No microphone.
- .NET SDK 10.0.404 (installed per user for this work). No Visual Studio installed; built with the `dotnet` CLI.
- No Deepgram, Anthropic or OpenAI API keys were available.
- No meeting applications installed (Chrome only).

## Build and tests

- `dotnet build AIVoiceCopilot.sln`: 0 errors, 0 warnings.
- `dotnet test`: **73 passed, 0 failed**. The suite was also run three consecutive times to check timing stability.

| Area | Tests |
|---|---|
| Transcript store and dedupe | 12 (interim replace, final promotion, duplicate and replayed finals, speaker separation, revisions, edit, search, normalisation) |
| Turn analysis and invalidation | 11 (questions in English and Spanish, continuation, mid-utterance penalty, greeting, complexity, filler vs new requirement, model routing) |
| Response parsing and prompt | 7 (exactly-two enforcement, partial-tag streaming, numbering, missing wrapper, prompt ordering) |
| Response buffer | 9 (hidden until reveal, instant publish, streaming reveal, stale rejection, cancellation, supersede, invalid response, hide and reshow, revealed draft keeps streaming) |
| Predictive engine (integration, offline provider, manual clock) | 11 (speculation hidden, F8 makes no new request, invalidate and regenerate, filler keeps draft, outdated never revealed, F8 miss path, same final processed once, user speech, pause, silence trigger, F9/F10) |
| Memory, knowledge, metrics, audio math | 8 |
| Infrastructure | 12 (Deepgram message parsing, URL, replay suppression; OpenAI SSE streaming and retryable 429; refusal-fallback model gating; SQLite upsert and delete; settings round trip) |
| Real WASAPI on host | 3 (device discovery; device loopback reaches Capturing and stops; process loopback activation reaches Capturing) |

## Phase status

| Phase | Status |
|---|---|
| 1. Environment and UI | **Done, verified.** Three-column layout, theme, resizable splitters, presets, mock conversation, interactive reveal simulation. Verified by rendering the real window (see `docs/screenshots`). |
| 2. Audio | **Implemented. Activation verified on real hardware.** Process loopback, device loopback, microphone, gate, echo guard, reconnection. Capture reached `Capturing` on the virtual speaker and in process-loopback mode. Captured audio *content* was not verified: nothing was playing, and no test tone was played on the remote session. Recovery after unplugging a device was not exercised (no physical devices). |
| 3. Transcription | **Implemented. Protocol handling unit-tested. Not verified against the live Deepgram service** (no key). Customer-only display and duplicate prevention are verified. Multilingual input is only configured (`language=multi`), not tested with real speech. |
| 4. AI | **Implemented.** The OpenAI-compatible streaming path is tested against recorded SSE. The Anthropic provider compiles against the official SDK (13.16.0) but **was not called live** (no key). Memory and the exactly-two-follow-ups rule are tested. |
| 5. Predictive processing | **Done, verified offline** (tests, benchmark scenarios, UI simulation). |
| 6. Universal integration | **Partly done.** Window discovery rules for Zoom, Teams, Meet, Discord, Telegram, WhatsApp, Workana, Skype, Slack and Webex; DWM live video; crop presets; side-by-side arrangement; global hotkeys with conflict reporting. **Not tested with any real meeting app** (none installed, no calls). DWM thumbnail placement was not visually verified, because snapshot mode renders the visual tree, which does not include compositor thumbnails. |
| 7. Optimization | **Local pipeline benchmarked** (below). Provider latency, CPU and RAM under a real call, and provider benchmarking (speed, quality, cost) are **not measured**: they need keys and real calls. |
| 8. Distribution | **Done, verified.** Self-contained single-file win-x64 exe (73.6 MB, zip 67.8 MB). The zip was extracted, `install.ps1` run, the installed exe ran its verification, and `uninstall.ps1` removed everything. The installer is a PowerShell script, not MSI or MSIX. |

## Measured performance

Release build, offline (no network), from `tools/AIVoiceCopilot.Benchmarks`. Full output is in
`docs/benchmarks/2026-12-02-benchmarks.txt`.

| Measurement | P50 | P95 | P99 |
|---|---|---|---|
| F8 reveal of a prepared response (buffer) | 2.1 µs | 3.7 µs | 13.8 µs |
| F8 command → content visible (engine, excludes WPF render) | 36 µs | 97 µs | 0.55 ms |
| Final transcript → hidden Ready (mock provider, no network) | 0.26 ms | 0.66 ms | 0.94 ms |
| Transcript apply (interim + final with dedupe) | 14 µs | 79 µs | 166 µs |
| Turn analysis | 8 µs | 12 µs | 36 µs |
| Prompt build with 30-turn memory | 76 µs | 115 µs | 312 µs |

The F8 publication target (10–50 ms) is met by a wide margin in-process. A WPF frame (about 16 ms at 60 Hz) still
has to be added before pixels change.

In the app's simulation run (`docs/benchmarks/2026-12-02-ui-simulation-metrics.csv`):

- `reveal.f8_latency_ms`: P50 0.20 ms, max 2.05 ms (2 reveals, both buffer hits);
- 4 AI requests and 1 invalidation for a 4-question scripted call;
- 1 injected duplicate final blocked.

The mock time-to-first-token (380 ms) is a configured delay, **not** a provider measurement.

Speculation scenarios (offline):

| Scenario | Requests | Invalidations | Correct content on F8 |
|---|---|---|---|
| Single question | 1 | 0 | yes |
| Question then filler | 1 | 0 | yes |
| Question then new requirement | 2 | 1 | yes |
| Statement then question | 2 | 1 | yes |

**Not yet measured:** audio capture latency on real audio, speech-to-text latency, real model time to first token
and completion latency, incorrect-prediction rate on real calls, and CPU/RAM during a live call. The app measures
and displays these (performance panel) once live keys are configured.

## Known limitations and open items

1. **Reference image.** The prompt referred to an attached reference image, but none was provided. The UI follows
   the written specification (palette, layout, proportions, controls). It should be compared against the image
   and adjusted.
2. **Live providers not exercised.** Deepgram, Claude and OpenAI calls need keys. The OpenAI default model IDs
   (`gpt-5-mini` / `gpt-5`) are placeholders.
3. **Meeting apps.** Per-platform validation (Meet, Workana, Discord, Telegram, Zoom, Teams, WhatsApp) has not been
   done. Video tiles are isolated with crop presets, so the right preset depends on each app's layout. An
   interactive region picker would be better.
4. **Deepgram Flux** (English turn-detection model) and **OpenAI realtime transcription** are not implemented.
   The `ITranscriptionSession` interface is ready for them.
5. **Parallel multi-model generation** is not implemented. By design only one model runs per request until
   benchmarks justify more.
6. **Prompt caching.** The Claude system prompt carries a cache breakpoint, but it is shorter than the minimum
   cacheable prefix, so it will not cache until the profile and knowledge content are moved into the cached
   prefix.
7. **External meeting controls** (mute or leave in the meeting app) are intentionally not provided: no supported
   integration exists. Ending the AI session never touches the call.
8. **Code signing.** The exe is unsigned, so SmartScreen may warn on first run.

## Local Windows validation procedure

On a Windows 10 2004+ or 11 PC with speakers or a headset:

1. Install from the zip (see README), start the app and click **Run simulation**. Press F8 when the pill shows
   *Ready*, then try F9, F10 and F11.
2. Settings: add Deepgram and Anthropic (or OpenAI) keys, choose application capture, and select the meeting app.
3. Start a test call (for example a second device joined to Meet, Zoom or Teams). Link the meeting window, set the
   crop presets, and click **Start AI session**.
4. Check that:
   - only the other party's words appear;
   - answers become *Ready* before you press F8;
   - F8 shows them instantly;
   - adding new requirements before F8 changes the answer.
5. Open **Performance details** and record P50/P95/P99 for `stt.final_latency_ms`, `ai.time_to_first_token_ms`,
   `ai.complete_ms` and `reveal.f8_latency_ms`, plus the buffer availability rate.
6. Unplug or switch the output device mid-call, and confirm capture resumes (status pill shows *Reconnecting*,
   then *Connected*).
