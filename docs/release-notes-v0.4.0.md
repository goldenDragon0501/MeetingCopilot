**AIVoice Copilot 0.4.0** is the zero-cost speed release. Everything runs locally and free: no API keys, no cloud,
no subscription.

## Download

`AIVoiceCopilot-0.4.0-win-x64.zip` (96.4 MB, Windows 10 2004+ / 11, x64)

SHA-256: `1ec90bbdda4919ce66590fb6a6b3b0a6b2ba1dce1c81afc4b75b75ab979a1c12`

To check the download in PowerShell, run the command below and compare the result with the value above:

```powershell
(Get-FileHash .\AIVoiceCopilot-0.4.0-win-x64.zip -Algorithm SHA256).Hash
```

### Install

1. Right-click the zip → *Properties* → tick *Unblock* (if shown) → OK, then extract it.
2. In the extracted folder:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Desktop
   ```
   It installs for the current user, needs no administrator rights or .NET, and replaces an older version in place.
3. Start **AIVoice Copilot** from the Start menu.
4. In **Settings**, download:
   - **Nemotron**, for speech;
   - **Qwen2.5 1.5B Q4_0**, for answers.
5. Pick a mode in Settings → Assistant. Settings from earlier versions are kept, as the **Custom** mode.

Before relying on it in calls:

- download `AIVoiceCopilot-hardware-benchmark.zip` from this release, extract it and double-click
  `Run-Benchmark.cmd` (it recommends a mode for your computer);
- follow `docs/REAL-CALL-VALIDATION.md`.

## Highlights

Measured on a 6-vCPU VPS with no GPU, under shared-host load.

- **Three free operating modes:** Maximum Speed, Balanced (default) and Maximum Quality.
- **Shorter answers in about half the time.** A compact one-line answer format, enforced by a grammar, cut output
  from about 95 to 56 tokens per answer. On 102 English, Portuguese and Spanish inquiries, the complete answer took
  P50 6.7 s against 12.9 s for v0.3.0 in the same period, with 102/102 valid answers.
- **Faster default model file.** Qwen2.5 1.5B Q4_0 generates about 17% faster than Q4_K_M on AVX2 CPUs.
- **End to end** on 34 spoken turns, against v0.3.0's own code in the same round:
  - **Balanced:** F8 → complete answer 6.0 s against 10.0 s.
  - **Maximum Speed:** final transcript 0.76 s after the customer stops; no answer was published without the
    customer's last words, against 31/34 and 17/34 for v0.3.0 across the two rounds.
- **Per-turn timeline** explaining exactly why an answer was or wasn't ready at F8.
- **Echo guard.** An answer that merely repeats the customer is regenerated, never shown as ready.
- **Fewer wasted restarts** early in a turn: 4.0 → 3.2 drafts per turn.

## Known limits

- **On CPU-only hardware like the test VPS, answers are still streaming when F8 is pressed right after the customer
  stops.** The first words appear after about 2 s; the complete answer after 6–10 s. The bottleneck is local
  generation speed (5–12 tokens/s).
- **GPUs were not tested** (none available). Also, 0.4.0 always uses its bundled CPU engine, even when the GPU
  (Vulkan) engine is downloaded. This will be fixed in 0.5.0.
- **Not production-ready yet:** compatibility with real customer calls and the response time on your own computer
  have not been verified.
- **Live meeting apps and microphones were not tested** (none on the test machine).

Details are in DEVELOPMENT_STATUS.md and docs/HARDWARE.md.
