# Benchmarks

The raw outputs of the 0.3.0 measurements, summarised in [DEVELOPMENT_STATUS.md](../../DEVELOPMENT_STATUS.md). The
tool that produced them is `tools/AIVoiceCopilot.LiveBench`.

| File | What it measures |
|---|---|
| `2026-12-02-llm-qwen2.5-1.5b-before.txt` | Real inference, Qwen2.5 1.5B with the 0.2 prompt. All 24 answers are included. |
| `2026-12-02-llm-qwen2.5-1.5b-after.txt` | The same model with the 0.3 prompt, grammar and language instruction. |
| `2026-12-02-llm-qwen2.5-0.5b.txt` | Qwen2.5 0.5B, 0.3 prompt. |
| `2026-12-02-llm-qwen3-1.7b.txt`, `…-langfix.txt` | Qwen3 1.7B, two runs. |
| `2026-12-02-stt-*.txt` | Speech providers on the identical 34-clip set: every reference and hypothesis, plus a summary. |
| `2026-12-02-e2e-*.txt` | The real-time pipeline (speech → engine → model → F8) on 6 customer turns, before and after. |
| `2026-12-02-ui-simulation-metrics-v0.3.csv` | Metrics from the offline UI simulation (mock model). |
| Earlier files | The 0.1 and 0.2 offline benchmarks. |

## Test audio

- **LibriSpeech test-clean** (English) and **Multilingual LibriSpeech test** (Spanish, Portuguese), both CC BY 4.0.
  `LiveBench fetch-stt` downloads them through the Hugging Face datasets API; the audio is not stored in the
  repository.
- **Technical sentences:** `tools/AIVoiceCopilot.LiveBench/scripts/make-technical-sentences.ps1` synthesises them
  with the Windows voices David and Zira.
- **Customer turns:** `tools/AIVoiceCopilot.LiveBench/scripts/make-customer-turns.ps1` synthesises multi-sentence
  turns with pauses.

```powershell
powershell -File tools\AIVoiceCopilot.LiveBench\scripts\make-technical-sentences.ps1 -Out C:\temp\tts
powershell -File tools\AIVoiceCopilot.LiveBench\scripts\make-customer-turns.ps1 -Out C:\temp\turns
LiveBench fetch-stt --data artifacts\sttdata --tts C:\temp\tts --per-lang 8
LiveBench fetch-stt --data artifacts\sttdata --tts C:\temp\turns --skip-mls
```

`scripts/run-stt-benchmarks.sh` runs every speech provider, one after another, on the same clip set.
