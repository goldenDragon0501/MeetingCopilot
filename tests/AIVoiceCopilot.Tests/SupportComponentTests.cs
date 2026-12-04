using AIVoiceCopilot.Core.Audio;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Tests;

public class MemoryAndKnowledgeTests
{
    [Fact]
    public void Extracts_budget_timeline_requirements_and_open_questions()
    {
        var memory = new ConversationMemory();
        memory.AddTurn("Our budget is around $40k. We need a first version within 3 months. Which cloud would you use?", null, null, answered: false);

        var facts = memory.Facts;
        Assert.Contains(facts, f => f.Category == FactCategory.Budget && f.Text.Contains("$40k"));
        Assert.Contains(facts, f => f.Category == FactCategory.Timeline);
        Assert.Contains(facts, f => f.Category == FactCategory.OpenQuestion);

        var ctx = memory.BuildContext();
        Assert.Contains("$40k", ctx);
        Assert.Contains("Conversation so far", ctx);
    }

    [Fact]
    public void The_conversation_only_grows_at_the_end_so_the_engine_cache_is_reused()
    {
        var memory = new ConversationMemory { MaxLogEntries = 6 };
        var previous = "";
        var rewrites = 0;
        for (var i = 0; i < 20; i++)
        {
            memory.AddTurn($"Turn {i}: our budget is $ {i}k and we need feature {i} by next month.", $"Answer {i}.", null, true);
            var ctx = memory.BuildContext();
            if (!ctx.StartsWith(previous, StringComparison.Ordinal)) rewrites++;
            previous = ctx;
        }
        // Only the block evictions rewrite the start: after turns 7, 10, 13, 16 and 19 (half of 6 dropped at a time).
        Assert.Equal(5, rewrites);
        Assert.Contains("exchanges omitted", previous);
        Assert.Contains("Budget", previous); // facts of the dropped exchanges are kept
        Assert.DoesNotContain("Customer: Turn 0:", previous); // the exchange itself is dropped; its facts above remain
    }

    [Fact]
    public void The_legacy_layout_rewrites_the_start_on_every_turn()
    {
        var memory = new ConversationMemory { AppendOnly = false };
        var previous = "";
        var rewrites = 0;
        for (var i = 0; i < 10; i++)
        {
            memory.AddTurn($"Turn {i}: our budget is $ {i}k and we need feature {i} by next month.", $"Answer {i}.", null, true);
            var ctx = memory.BuildContext();
            if (!ctx.StartsWith(previous, StringComparison.Ordinal)) rewrites++;
            previous = ctx;
        }
        Assert.True(rewrites >= 8);
    }

    [Fact]
    public void Context_stays_bounded_for_long_calls()
    {
        var memory = new ConversationMemory { MaxContextChars = 2000 };
        for (var i = 0; i < 200; i++)
            memory.AddTurn($"Turn {i}: we need feature number {i} with React and Postgres.", "Sure.", null, true);
        Assert.True(memory.BuildContext().Length <= 2001);
    }

    [Fact]
    public void Knowledge_search_ranks_relevant_passage_first()
    {
        var kb = new KnowledgeBase();
        kb.AddDocument("pricing.md", "Hourly rate is 60 USD. Fixed-price projects require a discovery phase.");
        kb.AddDocument("stack.md", "Preferred stack: .NET backend, React frontend, PostgreSQL database, deployed on Azure.");
        kb.AddDocument("about.md", "I have worked remotely since 2018 with clients in Europe.");

        var hits = kb.Search("which database and frontend do you use", top: 2);
        Assert.NotEmpty(hits);
        Assert.Equal("stack.md", hits[0].Source);
    }
}

public class MetricsAndAudioTests
{
    [Fact]
    public void Percentiles_use_nearest_rank()
    {
        var m = new LatencyMetrics();
        for (var i = 1; i <= 100; i++) m.Record("x", i);
        var s = m.Summarize("x")!;
        Assert.Equal(50, s.P50);
        Assert.Equal(95, s.P95);
        Assert.Equal(99, s.P99);
        Assert.Equal(100, s.Max);
    }

    [Fact]
    public void Availability_rate_counts_hits_and_streaming()
    {
        var m = new LatencyMetrics();
        m.Increment(MetricNames.RevealHit, 3);
        m.Increment(MetricNames.RevealStreaming, 1);
        m.Increment(MetricNames.RevealMiss, 1);
        Assert.Equal(0.8, m.BufferAvailabilityRate, 3);
    }

    [Fact]
    public void Rms_of_full_scale_square_wave_is_one()
    {
        var pcm = new byte[640];
        for (var i = 0; i < pcm.Length; i += 2)
        {
            short v = (i / 2) % 2 == 0 ? short.MaxValue : short.MinValue;
            pcm[i] = (byte)(v & 0xFF);
            pcm[i + 1] = (byte)((v >> 8) & 0xFF);
        }
        Assert.InRange(AudioMath.Rms(pcm), 0.99, 1.0);
        Assert.Equal(0, AudioMath.Rms(new byte[640]));
    }

    [Fact]
    public void Echo_guard_silences_mic_bleed_but_not_real_user_speech()
    {
        var gate = new AudioGate { NoiseGateDb = -60, EchoMarginDb = 6 };
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        gate.ObserveCustomer(new AudioChunk(Speaker.Customer, Array.Empty<byte>(), 0, 0.3, now));

        var bleed = new AudioChunk(Speaker.User, Array.Empty<byte>(), 0, 0.05, now);   // ~16 dB quieter than customer
        var talking = new AudioChunk(Speaker.User, Array.Empty<byte>(), 0, 0.4, now);  // louder than customer
        Assert.True(gate.ShouldSilence(bleed));
        Assert.False(gate.ShouldSilence(talking));
    }

    [Fact]
    public void Noise_gate_silences_quiet_chunks()
    {
        var gate = new AudioGate { NoiseGateDb = -50 };
        Assert.True(gate.ShouldSilence(new AudioChunk(Speaker.Customer, Array.Empty<byte>(), 0, 0.001, 0)));
        Assert.False(gate.ShouldSilence(new AudioChunk(Speaker.Customer, Array.Empty<byte>(), 0, 0.1, 0)));
    }
}
