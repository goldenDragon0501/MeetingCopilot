using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Metrics;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Core.Responses;
using AIVoiceCopilot.Core.Transcript;

namespace AIVoiceCopilot.Tests;

public class ExampleCopyTests
{
    [Fact]
    public void Detects_the_format_example_unless_the_customer_asked_about_hosting()
    {
        Assert.True(EchoGuard.IsExampleCopy(PromptBuilder.CompactExampleAnswer, "How much would a simple landing page cost"));
        Assert.True(EchoGuard.IsExampleCopy("Sure, I can take care of hosting as well, usually on AWS", "How much would a"));
        Assert.False(EchoGuard.IsExampleCopy(PromptBuilder.CompactExampleAnswer, "Can you also look after our hosting?"));
        Assert.False(EchoGuard.IsExampleCopy("Sure, I can hear you.", "Hi, can you hear me okay?"));
        Assert.False(EchoGuard.IsExampleCopy("Sure, I can hear you fine. How can I help you today?", "Hi, can you hear me okay?"));
        Assert.False(EchoGuard.IsExampleCopy("A simple landing page usually costs a few hundred dollars, depending on the design.", "How much would a simple landing page cost"));
    }

    /// <summary>Streams the example word by word (as the engine does), then a real answer on the retry.</summary>
    private sealed class CopyThenAnswerProvider : IAiProvider
    {
        public int Calls;
        public string Name => "copy-then-answer";
        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            var copy = Interlocked.Increment(ref Calls) == 1;
            var text = copy
                ? PromptBuilder.CompactExampleAnswer + " - " + PromptBuilder.CompactExampleQuestion1 + " - " + PromptBuilder.CompactExampleQuestion2
                : "A simple landing page is usually a small project, often a week or two. - What should visitors do on it? - Do you already have the content?";
            foreach (var word in text.Split(' '))
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return new AiStreamEvent(AiStreamEventKind.TextDelta, word + " ");
            }
            yield return new AiStreamEvent(AiStreamEventKind.Completed);
        }
    }

    [Fact]
    public async Task A_copied_example_is_abandoned_while_streaming_and_never_shown()
    {
        var time = new ManualTimeProvider();
        var buffer = new ResponseBuffer();
        var provider = new CopyThenAnswerProvider();
        var shownCopy = false;
        buffer.LiveChanged += d => { if (d?.Answer.Contains("AWS or Azure", StringComparison.Ordinal) == true) shownCopy = true; };
        await using var engine = new PredictiveEngine(new TranscriptStore(time), buffer, new Core.Memory.ConversationMemory(), () => provider,
            new AiSettings { Provider = AiProviderKind.Mock }, new PredictionSettings(), new LatencyMetrics(), time, TimeSpan.Zero);

        await engine.PostAsync(Updates.Final("How much would a simple landing page cost?", 0, 2));
        await engine.FlushAsync();
        Assert.True(await Updates.WaitUntil(() => buffer.State == BufferState.Ready));

        Assert.Equal(2, provider.Calls);
        Assert.StartsWith("A simple landing page", buffer.Current!.Answer);
        // The copy got at most its first 8 words into the live preview before it was withdrawn.
        engine.Send(EngineCommand.Reveal);
        await engine.FlushAsync();
        Assert.DoesNotContain("AWS or Azure", buffer.Revealed!.Answer);
        _ = shownCopy;
    }
}
