using System.Collections.Concurrent;
using System.Diagnostics;

namespace AIVoiceCopilot.Core.Metrics;

public static class MetricNames
{
    public const string AudioCapture = "audio.capture_ms";
    /// <summary>Time to recognise an utterance on this computer (interim and final passes).</summary>
    public const string Transcription = "stt.final_latency_ms";
    public const string StreamingDecode = "stt.stream_decode_ms";   // decode time per 20 ms chunk (streaming providers)
    public const string FirstPartial = "stt.first_partial_ms";      // speech start until the first partial text
    public const string EndOfTurn = "turn.end_detection_ms";
    public const string AiFirstToken = "ai.time_to_first_token_ms";
    public const string AiComplete = "ai.complete_ms";
    public const string RevealLatency = "reveal.f8_latency_ms";
    public const string RevealFirstText = "reveal.f8_to_first_text_ms"; // F8 until answer text is on screen
    public const string StaleRejected = "buffer.stale_rejected";        // F8 refused a draft whose meaning is outdated
    public const string SpeculativeLead = "buffer.ready_before_reveal_ms";

    public const string RevealHit = "buffer.reveal_hit";           // F8 found a Ready response
    public const string RevealStreaming = "buffer.reveal_streaming"; // F8 found a Generating response
    public const string RevealMiss = "buffer.reveal_miss";         // F8 had to start a request
    public const string Invalidations = "buffer.invalidations";
    public const string Generations = "ai.requests";
    public const string GenerationFailures = "ai.failures";
    public const string InputTokens = "ai.input_tokens";
    public const string OutputTokens = "ai.output_tokens";
    public const string CachedInputTokens = "ai.cached_input_tokens";
    public const string DuplicatesIgnored = "stt.duplicates_ignored";
}

public sealed record LatencySummary(string Name, int Count, double P50, double P95, double P99, double Max, double Mean);

/// <summary>
/// Lock-light latency recorder. Each metric keeps a fixed-size ring of recent samples; percentiles are
/// computed on demand (only when the performance panel or a benchmark asks), never on the hot path.
/// </summary>
public sealed class LatencyMetrics
{
    private sealed class Ring(int capacity)
    {
        private readonly double[] _values = new double[capacity];
        private int _next;
        private int _count;
        private readonly object _gate = new();

        public void Add(double v)
        {
            lock (_gate)
            {
                _values[_next] = v;
                _next = (_next + 1) % _values.Length;
                if (_count < _values.Length) _count++;
            }
        }

        public double[] Snapshot()
        {
            lock (_gate)
            {
                var copy = new double[_count];
                Array.Copy(_values, copy, _count);
                return copy;
            }
        }
    }

    private readonly ConcurrentDictionary<string, Ring> _rings = new();
    private readonly ConcurrentDictionary<string, long> _counters = new();
    private readonly int _capacity;

    public LatencyMetrics(int capacity = 4096) => _capacity = capacity;

    public static LatencyMetrics Shared { get; } = new();

    public void Record(string name, double milliseconds) =>
        _rings.GetOrAdd(name, _ => new Ring(_capacity)).Add(milliseconds);

    public void RecordSince(string name, long startTimestamp) =>
        Record(name, Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);

    public void Increment(string name, long by = 1) => _counters.AddOrUpdate(name, by, (_, v) => v + by);

    public long Counter(string name) => _counters.GetValueOrDefault(name);

    public IReadOnlyDictionary<string, long> Counters => new Dictionary<string, long>(_counters);

    public LatencySummary? Summarize(string name)
    {
        if (!_rings.TryGetValue(name, out var ring)) return null;
        var values = ring.Snapshot();
        if (values.Length == 0) return null;
        Array.Sort(values);
        return new LatencySummary(name, values.Length, Percentile(values, 0.50), Percentile(values, 0.95),
            Percentile(values, 0.99), values[^1], values.Average());
    }

    public IReadOnlyList<LatencySummary> SummarizeAll() =>
        _rings.Keys.Order().Select(Summarize).Where(s => s is not null).Select(s => s!).ToArray();

    /// <summary>Share of F8 presses that found a ready (or already-streaming) valid response.</summary>
    public double BufferAvailabilityRate
    {
        get
        {
            var hit = Counter(MetricNames.RevealHit);
            var streaming = Counter(MetricNames.RevealStreaming);
            var miss = Counter(MetricNames.RevealMiss);
            var total = hit + streaming + miss;
            return total == 0 ? double.NaN : (double)(hit + streaming) / total;
        }
    }

    public void Reset()
    {
        _rings.Clear();
        _counters.Clear();
    }

    /// <summary>Nearest-rank percentile on a sorted array.</summary>
    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return double.NaN;
        var rank = (int)Math.Ceiling(p * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }
}
