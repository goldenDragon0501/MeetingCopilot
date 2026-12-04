# Benchmarks

The raw outputs of the measurements, summarised in [DEVELOPMENT_STATUS.md](../../DEVELOPMENT_STATUS.md). The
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
| `2026-12-02-v0.4-raw-throughput.csv` | 0.4: `llama-bench` generation and prompt speed for 9 model/quantization pairs, 5 interleaved rounds, with the CPU load at each run. |
| `2026-12-02-v0.4-llm-*.txt` | 0.4: real inference on the 102 inquiries (en/pt/es), every answer printed. `v03-*` is the v0.3.0 prompt and model; `*-final` are the v0.4 candidates; `*-echo-retest*` are prompt experiments on the 27 echo-prone turns. |
| `2026-12-02-v0.4-speculative-decoding.txt` | 0.4: A/B with and without the 0.5B draft model. |
| `2026-12-02-v0.4-e2e-*.txt` | 0.4: real-time end to end on 34 spoken English turns, with the full timeline of every turn and its state at F8. `v030` was produced by the v0.3.0 tag's own code. `-run2` is the second round, after the early-restart fix. |
| `2026-12-03-v0.5-prompt-order-ab.txt`, `…-grammar-ab.txt` | 0.5: prompt order and answer grammar A/B on the 102 inquiries (interleaved). |
| `2026-12-03-v0.5-callmode-r1-*.txt`, `…-r2-*.txt` | 0.5: the real app in Text, Voice Call, Audio Only and Video Call on the same 34 spoken turns (`AIVoiceCopilot.exe --bench-callmode`), two rounds, every turn's timeline. `r2-VoiceCall-belownormal` is the same-session engine-priority comparison. `…-prio-*` and `…-mode-text` are the earlier priority runs. |
| `2026-12-04-v0.5-llm-quality-full.txt` | 0.5: response quality on the 102 inquiries with the final prompt: language, echo, concepts, follow-ups, generic introductions, invented experience or commitments, first sentence and completion time. |

The 0.4 test cases are in `tools/AIVoiceCopilot.LiveBench/LlmScenarios.cs` (102 inquiries). The spoken versions of
the English ones are made with `scripts/make-scenario-turns.ps1` (see `LiveBench export-scenarios`). To score
end-to-end answers, run `LiveBench score-e2e <files>`.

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

## 0.5 (branch dev/v0.5.0)

| File | What it measures |
|---|---|
| `2026-12-03-v0.5-prompt-order-ab.txt` | The 0.4 and 0.5 prompt orders on all 102 inquiries, interleaved, with a growing-turn draft first. Every answer is printed. `LiveBench order-ab`. |
| `2026-12-03-v0.5-grammar-ab.txt` | The 0.4 and 0.5 compact grammars on 30 inquiries, interleaved. `LiveBench grammar-ab`. |
| `2026-12-03-v0.5-callmode-*.txt` | The real app (`AIVoiceCopilot.exe --bench-callmode <mode> --player <LiveBench.exe> --data artifacts\sttdata --out <file> [--engine-priority belownormal]`) on the 34 spoken inquiries, with each turn's state at F8. `prio-*` are Voice Call runs at normal and below-normal engine priority; `mode-text` is Text mode. |
