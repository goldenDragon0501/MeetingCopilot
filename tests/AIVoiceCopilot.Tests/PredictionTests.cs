using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.Tests;

public class TurnAnalyzerTests
{
    [Fact]
    public void Question_with_question_mark_and_silence_scores_high()
    {
        var a = TurnAnalyzer.Analyze("How would you handle authentication for the mobile app?", 900, providerSpeechFinal: true);
        Assert.Equal(InquiryIntent.Question, a.Intent);
        Assert.True(a.EndOfTurnScore >= 0.75, $"score {a.EndOfTurnScore}");
    }

    [Fact]
    public void Trailing_conjunction_means_customer_is_still_talking()
    {
        var a = TurnAnalyzer.Analyze("We need the dashboard to show live orders and", 300, providerSpeechFinal: false);
        Assert.True(a.EndOfTurnScore < 0.3, $"score {a.EndOfTurnScore}");
    }

    [Fact]
    public void Mid_utterance_gap_scores_lower_than_real_pause()
    {
        const string text = "How would you design real time updates so it can scale";
        var mid = TurnAnalyzer.Analyze(text, 600, false, midUtterance: true);
        var paused = TurnAnalyzer.Analyze(text, 600, false, midUtterance: false);
        Assert.True(mid.EndOfTurnScore < paused.EndOfTurnScore);
        Assert.True(mid.EndOfTurnScore < 0.45);
    }

    [Fact]
    public void Spanish_question_is_detected() =>
        Assert.Equal(InquiryIntent.Question, TurnAnalyzer.Analyze("¿Cuánto tiempo tomaría el proyecto?", 800, true).Intent);

    [Fact]
    public void Greeting_is_not_mistaken_for_closing() =>
        Assert.Equal(InquiryIntent.Greeting, TurnAnalyzer.Analyze("Hi, thanks for joining the call today.", 800, true).Intent);

    [Fact]
    public void Multi_topic_technical_question_is_complex()
    {
        var a = TurnAnalyzer.Analyze("What database and cloud architecture would you use for the API integration?", 900, true);
        Assert.Equal(InquiryComplexity.Complex, a.Complexity);
    }

    [Fact]
    public void Simple_question_is_simple() =>
        Assert.Equal(InquiryComplexity.Simple, TurnAnalyzer.Analyze("Are you available next week?", 900, true).Complexity);

    [Fact]
    public void Filler_words_do_not_invalidate_a_draft() =>
        Assert.False(BasisComparer.IsMaterialChange("Can you build the admin panel?", "Can you build the admin panel? Um, yeah, so"));

    [Fact]
    public void New_requirements_invalidate_a_draft() =>
        Assert.True(BasisComparer.IsMaterialChange("Can you build the admin panel?",
            "Can you build the admin panel? It also needs Stripe payments."));

    [Fact]
    public void Appearing_question_invalidates_a_statement_draft() =>
        Assert.True(BasisComparer.IsMaterialChange("We use React", "We use React, right?"));

    [Fact]
    public void Model_router_uses_strong_tier_for_complex_and_detailed()
    {
        var settings = new AiSettings { Provider = AiProviderKind.LocalEngine, LocalStrongModelFile = "strong.gguf" };
        var simple = TurnAnalyzer.Analyze("Are you available next week?", 900, true);
        var complex = TurnAnalyzer.Analyze("What database and cloud architecture would you use for the API integration?", 900, true);

        Assert.Equal(ModelTier.Fast, ModelRouter.ChooseTier(settings, ResponseKind.Standard, simple));
        Assert.Equal(ModelTier.Strong, ModelRouter.ChooseTier(settings, ResponseKind.Standard, complex));
        Assert.Equal(ModelTier.Strong, ModelRouter.ChooseTier(settings, ResponseKind.Detailed, simple));
        Assert.Equal(ModelCatalog.DefaultFastLlm.FileName, ModelRouter.ModelFor(settings, ModelTier.Fast));
        Assert.Equal("strong.gguf", ModelRouter.ModelFor(settings, ModelTier.Strong));

        // Without a strong model everything stays on the fast one.
        settings.LocalStrongModelFile = string.Empty;
        Assert.Equal(ModelTier.Fast, ModelRouter.ChooseTier(settings, ResponseKind.Detailed, complex));
        settings.LocalStrongModelFile = "strong.gguf";

        settings.UseStrongModelForComplex = false;
        Assert.Equal(ModelTier.Fast, ModelRouter.ChooseTier(settings, ResponseKind.Detailed, complex));
    }
}

public class ResponseParserTests
{
    [Fact]
    public void Parses_answer_and_exactly_two_follow_ups()
    {
        var p = StreamingResponseParser.Parse("<answer>Sure, we can do that.</answer>\n<q1>When do you need it?</q1>\n<q2>Who are the users?</q2>");
        Assert.True(p.IsValid);
        Assert.Equal("Sure, we can do that.", p.Answer);
        Assert.Equal(2, p.FollowUps.Count);
    }

    [Fact]
    public void Streaming_hides_partial_closing_tag_and_exposes_answer_early()
    {
        var parser = new StreamingResponseParser();
        parser.Append("<answer>We can start with");
        var mid = parser.Append(" a prototype.</ans");
        Assert.Equal("We can start with a prototype.", mid.Answer);
        Assert.False(mid.AnswerComplete);
        Assert.False(mid.IsValid);
    }

    [Fact]
    public void Missing_second_question_is_invalid()
    {
        var p = StreamingResponseParser.Parse("<answer>Yes.</answer><q1>When?</q1>");
        Assert.False(p.IsValid);
        Assert.Single(p.FollowUps);
    }

    [Fact]
    public void Extra_questions_are_ignored_so_ui_gets_exactly_two()
    {
        var p = StreamingResponseParser.Parse("<answer>Yes.</answer><q1>A?</q1><q2>B?</q2><q3>C?</q3>");
        Assert.True(p.IsValid);
        Assert.Equal(new[] { "A?", "B?" }, p.FollowUps);
    }

    [Fact]
    public void Numbering_is_stripped_from_questions()
    {
        var p = StreamingResponseParser.Parse("<answer>Ok.</answer><q1>1. First?</q1><q2>2) Second?</q2>");
        Assert.Equal("First?", p.FollowUp1);
        Assert.Equal("Second?", p.FollowUp2);
    }

    [Fact]
    public void Tolerates_missing_answer_wrapper()
    {
        var p = StreamingResponseParser.Parse("Happy to help with that.\n<q1>What is the deadline?</q1><q2>What is the budget?</q2>");
        Assert.True(p.IsValid);
        Assert.Equal("Happy to help with that.", p.Answer);
    }

    [Fact]
    public void Prompt_puts_customer_turn_last_and_keeps_system_prompt_constant()
    {
        var analysis = TurnAnalyzer.Analyze("What is your rate?", 900, true);
        var prompt = PromptBuilder.BuildUserPrompt(new PromptInput("What is your rate?", analysis, ResponseKind.Standard,
            "Logistics app", null, "auto", "Customer: hello", Array.Empty<Core.Knowledge.KnowledgeHit>(), null));
        Assert.True(prompt.IndexOf("<conversation_so_far>", StringComparison.Ordinal) < prompt.IndexOf("<customer_just_said>", StringComparison.Ordinal));
        Assert.Contains("exactly two", PromptBuilder.SystemPrompt);
        Assert.Contains("Never invent", PromptBuilder.SystemPrompt);
    }
}
