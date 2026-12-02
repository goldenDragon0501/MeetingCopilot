using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Responses;

namespace AIVoiceCopilot.Tests;

public class ResponseBufferTests
{
    private static readonly ParsedResponse Valid = new("Answer text.", "Q1?", "Q2?", true);

    [Fact]
    public void Prepared_content_is_never_emitted_before_reveal()
    {
        var buffer = new ResponseBuffer();
        var emitted = new List<DraftSnapshot?>();
        buffer.RevealedChanged += emitted.Add;

        var d = buffer.Begin(ResponseKind.Standard, 1, "basis", 1, "m", ModelTier.Fast, revealWhenAvailable: false);
        buffer.Update(d, new ParsedResponse("Answ", null, null, false));
        buffer.Complete(d, Valid);

        Assert.Equal(BufferState.Ready, buffer.State);
        Assert.Empty(emitted);
        Assert.Null(buffer.Revealed);
    }

    [Fact]
    public void Reveal_of_ready_draft_publishes_instantly()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "basis", 1, "m", ModelTier.Fast, false);
        buffer.Complete(d, Valid);

        var outcome = buffer.TryReveal(_ => true, out var shown);

        Assert.Equal(RevealOutcome.Ready, outcome);
        Assert.Equal(BufferState.Published, buffer.State);
        Assert.Equal("Answer text.", shown!.Answer);
        Assert.Equal(2, shown.FollowUps.Count);
    }

    [Fact]
    public void Reveal_while_generating_streams_remaining_content()
    {
        var buffer = new ResponseBuffer();
        var seen = new List<string>();
        buffer.RevealedChanged += s => { if (s is not null) seen.Add(s.Answer); };

        var d = buffer.Begin(ResponseKind.Standard, 1, "basis", 1, "m", ModelTier.Fast, false);
        buffer.Update(d, new ParsedResponse("Ans", null, null, false));
        Assert.Equal(RevealOutcome.Streaming, buffer.TryReveal(_ => true, out _));
        buffer.Update(d, new ParsedResponse("Answer te", null, null, false));
        buffer.Complete(d, Valid);

        Assert.Equal(new[] { "Ans", "Answer te", "Answer text." }, seen);
        Assert.Equal(BufferState.Published, buffer.State);
    }

    [Fact]
    public void Stale_draft_is_rejected_on_reveal()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "old question", 1, "m", ModelTier.Fast, false);
        buffer.Complete(d, Valid);

        var outcome = buffer.TryReveal(draft => draft.BasisText == "new question", out var shown);

        Assert.Equal(RevealOutcome.Nothing, outcome);
        Assert.Null(shown);
        Assert.Null(buffer.Revealed);
    }

    [Fact]
    public void Invalidate_cancels_in_flight_request_and_ignores_late_tokens()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "b", 1, "m", ModelTier.Fast, false);
        Assert.True(buffer.Invalidate());
        Assert.True(d.Token.IsCancellationRequested);
        Assert.Equal(BufferState.Invalidated, buffer.State);

        buffer.Complete(d, Valid); // late completion must be ignored
        Assert.Equal(BufferState.Invalidated, buffer.State);
        Assert.Equal(RevealOutcome.Nothing, buffer.TryReveal(_ => true, out _));
    }

    [Fact]
    public void Newer_draft_supersedes_older_one()
    {
        var buffer = new ResponseBuffer();
        var first = buffer.Begin(ResponseKind.Standard, 1, "a", 1, "m", ModelTier.Fast, false);
        var second = buffer.Begin(ResponseKind.Standard, 1, "a b c", 2, "m", ModelTier.Fast, false);
        Assert.True(first.Token.IsCancellationRequested);
        buffer.Complete(first, Valid);
        Assert.Equal(BufferState.Generating, buffer.State);
        buffer.Complete(second, Valid);
        Assert.Equal(BufferState.Ready, buffer.State);
        Assert.Equal(second.Id, buffer.Current!.DraftId);
    }

    [Fact]
    public void Invalid_response_without_two_follow_ups_fails()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "a", 1, "m", ModelTier.Fast, false);
        buffer.Complete(d, new ParsedResponse("Answer", "Only one?", null, true));
        Assert.Equal(BufferState.Failed, buffer.State);
        Assert.Equal(RevealOutcome.Nothing, buffer.TryReveal(_ => true, out _));
    }

    [Fact]
    public void Hide_then_reveal_shows_same_draft_again_without_new_request()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "a", 1, "m", ModelTier.Fast, false);
        buffer.Complete(d, Valid);
        buffer.TryReveal(_ => true, out _);
        buffer.Hide();
        Assert.Null(buffer.Revealed);
        Assert.Equal(RevealOutcome.Reshown, buffer.TryReveal(_ => true, out var again));
        Assert.Equal(d.Id, again!.DraftId);
    }

    [Fact]
    public void Revealed_draft_keeps_streaming_after_new_turn_starts()
    {
        var buffer = new ResponseBuffer();
        var d = buffer.Begin(ResponseKind.Standard, 1, "a", 1, "m", ModelTier.Fast, revealWhenAvailable: true);
        buffer.BeginNewTurn();
        buffer.Update(d, new ParsedResponse("Still streaming", null, null, false));
        Assert.Equal("Still streaming", buffer.Revealed!.Answer);
        Assert.False(d.Token.IsCancellationRequested);
    }
}
