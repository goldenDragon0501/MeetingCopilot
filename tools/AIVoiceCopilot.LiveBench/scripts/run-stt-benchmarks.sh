#!/usr/bin/env bash
# Runs every speech provider on the identical clip set, one after another (no CPU contention).
cd /c/Users/Administrator/Documents/Projects/MeetingCopilot
export DOTNET_ROOT="$LOCALAPPDATA/Microsoft/dotnet"
B=artifacts/livebench/AIVoiceCopilot.LiveBench.exe
D=artifacts/sttdata
O=docs/benchmarks
TERMS="API|Kubernetes|PostgreSQL|React|TypeScript|React Native|Shopify|ERP|Stripe|webhooks|Node|Redis|Docker|Kafka|Snowflake|single sign-on|Azure|OAuth|dashboard|BigQuery|GraphQL|microservices|AWS Lambda|Flutter|Kotlin|Android"
run() { local name=$1; shift; echo "=== $name"; $B stt "$@" --data $D --out $O/2026-12-02-stt-$name.txt | sed -n '/^Summary/,$p'; }

run whisper-base-before   --provider whisper --endpoint-min 650 --endpoint-max 650 --interim 700 --label "0.2.0 timings"
run whisper-base-after    --provider whisper --endpoint-min 300 --endpoint-max 650 --interim 450 --label "0.3 timings"
run zipformer-en          --provider sherpa:sherpa-onnx-streaming-zipformer-en-2023-06-26 --lang en
run zipformer-en-keyterms --provider sherpa:sherpa-onnx-streaming-zipformer-en-2023-06-26 --lang en --keyterms "$TERMS"
run nemotron-multi        --provider sherpa:sherpa-onnx-nemotron-3.5-asr-streaming-0.6b-320ms-int8-2026-06-11
run deepgram-flux --provider deepgram || echo "=== deepgram-flux failed (see above)"
