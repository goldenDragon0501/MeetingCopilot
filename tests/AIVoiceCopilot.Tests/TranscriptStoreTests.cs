using AIVoiceCopilot.Core.Text;
using AIVoiceCopilot.Core.Transcript;
using static AIVoiceCopilot.Tests.Updates;

namespace AIVoiceCopilot.Tests;

public class TranscriptStoreTests
{
    [Fact]
    public void Interim_updates_replace_in_place_and_final_promotes_same_segment()
    {
        var store = new TranscriptStore();
        var a = store.Apply(Interim("how would", 0, 0.6));
        var b = store.Apply(Interim("how would you design", 0, 1.2));
        var c = store.Apply(Final("How would you design it?", 0, 1.6));

        Assert.Equal(TranscriptChangeKind.InterimUpdated, a.Kind);
        Assert.Equal(a.Segment!.Id, b.Segment!.Id);
        Assert.Equal(TranscriptChangeKind.Finalized, c.Kind);
        Assert.Equal(a.Segment.Id, c.Segment!.Id);
        Assert.Single(store.GetFinals());
        Assert.Null(store.GetInterim(Speaker.Customer));
    }

    [Fact]
    public void Identical_interim_is_ignored()
    {
        var store = new TranscriptStore();
        store.Apply(Interim("hello there", 0, 1));
        var rev = store.Revision;
        var again = store.Apply(Interim("hello there", 0, 1));
        Assert.Equal(TranscriptChangeKind.DuplicateIgnored, again.Kind);
        Assert.Equal(rev, store.Revision);
    }

    [Fact]
    public void Duplicate_final_with_same_timing_is_never_stored_twice()
    {
        var store = new TranscriptStore();
        store.Apply(Final("We need it by Friday.", 3.0, 4.5));
        var dup = store.Apply(Final("We need it by Friday.", 3.0, 4.5));

        Assert.Equal(TranscriptChangeKind.DuplicateIgnored, dup.Kind);
        Assert.Single(store.GetFinals());
        Assert.Equal(1, store.DuplicatesIgnored);
    }

    [Fact]
    public void Replayed_partial_final_inside_existing_range_is_ignored()
    {
        var store = new TranscriptStore();
        store.Apply(Final("The budget is forty thousand dollars for phase one.", 10, 14));
        var replay = store.Apply(Final("forty thousand dollars", 11, 12.5));
        Assert.Equal(TranscriptChangeKind.DuplicateIgnored, replay.Kind);
        Assert.Single(store.GetFinals());
    }

    [Fact]
    public void Same_words_from_a_different_speaker_are_not_duplicates()
    {
        var store = new TranscriptStore();
        store.Apply(Final("Sounds good.", 1, 2, Speaker.Customer));
        var user = store.Apply(Final("Sounds good.", 1, 2, Speaker.User));
        Assert.Equal(TranscriptChangeKind.Finalized, user.Kind);
        Assert.Equal(2, store.GetFinals().Count);
    }

    [Fact]
    public void Customer_revision_changes_only_for_customer_speech()
    {
        var store = new TranscriptStore();
        var start = store.CustomerRevision;
        store.Apply(Final("I will check that.", 0, 1, Speaker.User));
        Assert.Equal(start, store.CustomerRevision);
        store.Apply(Final("Great, thanks.", 2, 3, Speaker.Customer));
        Assert.True(store.CustomerRevision > start);
    }

    [Fact]
    public void Edit_updates_text_marks_edited_and_bumps_revision()
    {
        var store = new TranscriptStore();
        var seg = store.Apply(Final("We use postgress", 0, 2)).Segment!;
        var rev = store.CustomerRevision;
        Assert.True(store.Edit(seg.Id, "We use PostgreSQL"));
        var edited = store.GetFinals().Single();
        Assert.Equal("We use PostgreSQL", edited.Text);
        Assert.True(edited.IsEdited);
        Assert.True(store.CustomerRevision > rev);
    }

    [Fact]
    public void Search_matches_case_and_accent_insensitively()
    {
        var store = new TranscriptStore();
        store.Apply(Final("Necesitamos integración con Stripe.", 0, 2));
        store.Apply(Final("And a mobile app.", 3, 4));
        Assert.Single(store.Search("integracion"));
        Assert.Single(store.Search("STRIPE"));
    }

    [Fact]
    public void Empty_final_clears_pending_interim()
    {
        var store = new TranscriptStore();
        store.Apply(Interim("uh", 0, 0.3));
        store.Apply(new TranscriptUpdate(Speaker.Customer, "", true, TimeSpan.Zero, TimeSpan.FromSeconds(0.3)));
        Assert.Null(store.GetInterim(Speaker.Customer));
        Assert.Empty(store.GetFinals());
    }

    [Theory]
    [InlineData("Hello, World!", "hello world")]
    [InlineData("  Integração   rápida ", "integracao rapida")]
    [InlineData("¿Cuánto cuesta?", "cuanto cuesta")]
    public void Normalizer_lowercases_and_strips_punctuation_and_accents(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.Normalize(input));
}
