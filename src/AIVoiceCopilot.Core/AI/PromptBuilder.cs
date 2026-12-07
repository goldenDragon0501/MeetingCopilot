using System.Text;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Memory;
using AIVoiceCopilot.Core.Prediction;

namespace AIVoiceCopilot.Core.AI;

public sealed record PromptInput(
    string CurrentTurn,
    TurnAnalysis Analysis,
    ResponseKind Kind,
    string? MeetingTopic,
    string? UserProfile,
    string? ResponseLanguage,
    string ConversationContext,
    IReadOnlyList<KnowledgeHit> Knowledge,
    string? PreviousAnswer,
    Settings.ResponseLength Length = Settings.ResponseLength.Adaptive)
{
    /// <summary>
    /// 0.5: instructions come before the customer's words, so a restarted draft (same turn, more words) reuses the
    /// engine's prompt cache up to the new words and only re-reads those plus a one-line reminder. False restores the
    /// 0.4 order (benchmarks).
    /// </summary>
    public bool InstructionsBeforeTurn { get; init; } = true;

    /// <summary>
    /// 0.5: tell the model to answer first and keep its questions for the two follow-ups. The 1.5B model often only
    /// asked questions back, mostly in Spanish. Measured on the 102 inquiries: answers that only ask back 20 → 8,
    /// expected concepts 79% → 85%, with echo, language and invented-price counts unchanged. False restores 0.4.
    /// </summary>
    public bool DirectAnswer { get; init; } = true;
}

/// <summary>
/// Builds prompts. The system prompt is constant so providers can cache it; everything that changes per
/// request goes into the user message, ordered from most stable to most volatile.
/// </summary>
public static class PromptBuilder
{
    private const string Guidance =
        """
        You help a professional who is on a live voice or video call with a customer. You read what the customer
        just said and write what the professional could say next, out loud, in first person.

        Voice and tone:
        - Formal yet conversational: polished and respectful, but warm and relaxed, the way an experienced
          consultant actually talks on a call. Never stiff, never salesy.
        - Natural spoken rhythm: contractions (I'd, we'll, that's), smooth transitions such as "So,",
          "That makes sense.", "Honestly,", "The way I'd approach it is...".
        - Be brief: for a simple question, 1 or 2 short sentences (about 20 to 40 words). Use up to 4 sentences
          only when the question is technically complex. No introductions, headings, repetition, lists,
          markdown, emojis, URLs or code: it must be easy to say aloud.
        - Answer in the language the customer is speaking, unless a response language is given.

        Accuracy:
        - Respond to exactly what the customer said, with technically sound substance. If they asked something,
          answer it. If they are telling you about themselves, their work or their business, react to it and
          add one specific, relevant remark from your side.
        - You are the professional, never the customer: never claim their job, skills or experience as your own.
        - Never invent facts about the professional: no made-up projects, clients, credentials, prices, rates,
          dates or deadlines. If a detail like that is needed and not in the context, say you'd like to confirm
          it, or ask about it. Do not invent customer requirements either.

        Then write exactly two follow-up questions the professional could ask next, each under 12 words. They
        must sound like a native speaker thinking out loud on a call, not like a survey or a form:
        - relaxed and specific to what was just said;
        - good openings: "Out of curiosity, ...", "How are you handling ... today?", "What would ... look like
          for you?", "Is ... something you'd want from day one, or later?", "When you say ..., do you mean ...?";
        - avoid rigid phrasing such as "Could you please specify...", "What are your requirements regarding...".
        """;

    /// <summary>Tagged output, for servers without grammar support (self-hosted, cloud).</summary>
    public const string SystemPrompt = Guidance +
        """


        Output format: exactly these three tags, each on one line, with nothing before or after them. Write real
        content inside the tags. Example for a customer asking about a reporting dashboard:
        <answer>That makes sense. I'd start with the two or three numbers you check every morning, get those live first, and build out from there.</answer>
        <q1>Out of curiosity, where does that sales data live today?</q1>
        <q2>Is mobile access something you'd want from day one?</q2>
        """;

    /// <summary>
    /// Compact output for the built-in engine, where a grammar enforces it: one line, "answer - question? - question?".
    /// The tags of the tagged format cost about 18 output tokens per answer (about 1.5 s on a 6-core CPU); the
    /// separators cost about 4, and the one-line shape lets small models stop naturally after the second question.
    /// </summary>
    public const string CompactSystemPrompt = Guidance +
        """


        You are the professional replying. Never repeat, quote or rephrase the customer's message: answer it.

        Output format: one line and nothing else: your spoken reply, then " - ", then your first follow-up question,
        then " - ", then your second follow-up question. Example, for a customer who asked "Can you also look after
        our hosting?":

        """ + CompactExampleAnswer + " - " + CompactExampleQuestion1 + " - " + CompactExampleQuestion2 +
        """


        Example, for a customer who said "We're a small dental clinic and we still book every appointment by phone.":

        """ + CompactStatementAnswer + " - " + CompactStatementQuestion1 + " - " + CompactStatementQuestion2;

    /// <summary>The format example in <see cref="CompactSystemPrompt"/>. Small models sometimes copy it when the
    /// customer has said little; <see cref="EchoGuard.IsExampleCopy"/> rejects such answers.</summary>
    public const string CompactExampleAnswer =
        "Sure, I can take care of hosting as well, usually on AWS or Azure depending on what you run today.";
    public const string CompactExampleQuestion1 = "Out of curiosity, where is it hosted at the moment?";
    public const string CompactExampleQuestion2 = "Is uptime or cost the bigger priority for you?";

    /// <summary>
    /// 0.5.2: a second example, for a customer who tells rather than asks. With only the hosting question as an example,
    /// the 1.5B model answered statements as if they were requests: a bakery got AWS hosting advice, and two of 15
    /// statements were repeated back (statements benchmark).
    /// </summary>
    public const string CompactStatementAnswer =
        "That's very common for a clinic your size, and the phone tends to get busiest exactly when the front desk is.";
    public const string CompactStatementQuestion1 = "Roughly how many appointments do you book in a week?";
    public const string CompactStatementQuestion2 = "Do patients ever ask if they can book online?";

    public static string SystemPromptFor(bool compact) => compact ? CompactSystemPrompt : SystemPrompt;

    public static string BuildUserPrompt(PromptInput input)
    {
        var sb = new StringBuilder(2048);

        if (!string.IsNullOrWhiteSpace(input.UserProfile))
            sb.Append("<professional_profile>\n").Append(input.UserProfile.Trim()).Append("\n</professional_profile>\n\n");

        if (!string.IsNullOrWhiteSpace(input.MeetingTopic))
            sb.Append("<meeting_topic>").Append(input.MeetingTopic.Trim()).Append("</meeting_topic>\n\n");

        // 0.5: the conversation (append-only, see ConversationMemory) comes before the reference material, which is
        // retrieved for each turn: changing passages then no longer force the engine to re-read the whole history.
        if (!string.IsNullOrWhiteSpace(input.ConversationContext))
            sb.Append("<conversation_so_far>\n").Append(input.ConversationContext.Trim()).Append("\n</conversation_so_far>\n\n");

        if (input.Knowledge.Count > 0)
        {
            sb.Append("<reference_material>\n");
            foreach (var hit in input.Knowledge)
                sb.Append("[").Append(hit.Source).Append("] ").Append(hit.Text.Trim()).Append('\n');
            sb.Append("</reference_material>\n\n");
        }

        if (input.InstructionsBeforeTurn)
        {
            AppendInstructions(sb, input, includeVolatile: false);
            sb.Append("\n\n<customer_just_said>\n").Append(input.CurrentTurn.Trim()).Append("\n</customer_just_said>\n\n");
            // Short, so a restart re-reads little; the end of the prompt is where small models look (echo guard).
            if (input.Analysis.Intent != InquiryIntent.Greeting && input.Analysis.EndOfTurnScore < 0.45)
                sb.Append("They may still be finishing their thought. ");
            // The language is named here too: before the turn alone, a 1.5B model still answered 8 of 68 Portuguese and
            // Spanish turns in English (0.5 quality benchmark).
            // 0.5.2: a statement (no question) gets its own reminder. Telling a 1.5B model to "acknowledge" it made it repeat
            // the customer (5 of 15 statements copied word for word); naming an opener of its own did not (statements
            // benchmark). The opener is given in the reply language: an English one pulled 4 of 10 pt/es answers into English.
            var lang = TargetLanguage(input);
            if (IsStatement(input.Analysis))
            {
                var opener = lang switch { "Portuguese" => "Faz sentido.", "Spanish" => "Tiene sentido.", null => "That makes sense.", _ => null };
                sb.Append("They told you this; they did not ask anything. ")
                  .Append(lang is null ? "Reply" : $"In {lang}, reply")
                  .Append(" as the professional: start with your own short reaction")
                  .Append(opener is null ? "" : $" (such as \"{opener}\")")
                  .Append(", then one specific remark of yours, then your two questions.");
                return sb.ToString();
            }
            sb.Append(lang is { } l ? $"Reply in {l} as the professional, without repeating their words." : "Reply as the professional, without repeating their words.");
            return sb.ToString();
        }

        sb.Append("<customer_just_said>\n").Append(input.CurrentTurn.Trim()).Append("\n</customer_just_said>\n\n");
        AppendInstructions(sb, input, includeVolatile: true);
        return sb.ToString();
    }

    /// <summary>The customer is telling, not asking: a statement about themselves, their work, their business or a
    /// requirement, with no question in it.</summary>
    public static bool IsStatement(TurnAnalysis analysis) =>
        analysis.Intent == InquiryIntent.Information && !analysis.LooksLikeQuestion;

    /// <summary>The language the answer must be in when it is not English: the configured response language, or the
    /// detected language of the turn. Null for English or when unknown.</summary>
    public static string? TargetLanguage(PromptInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.ResponseLanguage) &&
            !input.ResponseLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var name = LanguageGuess.NameOf(input.ResponseLanguage.Trim());
            return name.Equals("English", StringComparison.OrdinalIgnoreCase) || name.Equals("en", StringComparison.OrdinalIgnoreCase) ? null : name;
        }
        return LanguageGuess.Detect(input.CurrentTurn) is { } code && code != "en" ? LanguageGuess.NameOf(code) : null;
    }

    /// <summary>
    /// The instruction block. Everything in it depends only on settings and on what kind of turn this is, so it stays
    /// identical while the customer adds words; <paramref name="includeVolatile"/> adds the line that depends on the
    /// end-of-turn score and the closing reminder (0.4 order).
    /// </summary>
    private static void AppendInstructions(StringBuilder sb, PromptInput input, bool includeVolatile)
    {
        sb.Append("<instructions>\n");
        sb.Append(input.Kind switch
        {
            ResponseKind.Detailed =>
                "Give a more thorough answer than usual (up to about 7 sentences), still natural and easy to say out loud.\n",
            ResponseKind.Alternative =>
                "Give a different answer from the previous suggestion: take another angle or approach.\n",
            _ when input.Length == Settings.ResponseLength.Short => "Keep the answer to one or two short sentences.\n",
            _ when input.Length == Settings.ResponseLength.Detailed && input.Analysis.Complexity == InquiryComplexity.Complex =>
                "This is a technical question: give a fuller, concrete explanation (up to 5 sentences), still easy to say out loud.\n",
            _ => "Keep it short, natural and conversational.\n",
        });
        if (input.Kind == ResponseKind.Alternative && !string.IsNullOrWhiteSpace(input.PreviousAnswer))
            sb.Append("Previous suggestion (do not repeat it): ").Append(input.PreviousAnswer.Trim()).Append('\n');
        if (input.DirectAnswer && input.Analysis.Intent != InquiryIntent.Greeting)
            sb.Append("Answer it directly first: give a recommendation, an explanation or a clear yes or no. Keep your questions for the two follow-ups.\n");
        // 0.5.1: the 1.5B model promised that a customer's budget was enough without knowing the scope ("O orçamento de
        // 25.000 reais também é suficiente"). EchoGuard.PromisesBudgetIsEnough backs this up.
        if (input.Analysis.Intent != InquiryIntent.Greeting && EchoGuard.MentionsBudget(input.CurrentTurn))
            sb.Append("They mentioned their budget: do not say whether it is enough, because the scope is not known yet. Say what the cost depends on.\n");
        if (input.Analysis.Intent == InquiryIntent.Greeting)
            sb.Append("The customer is greeting you: reply briefly and warmly, and ease into the conversation.\n");
        else if (includeVolatile && input.Analysis.EndOfTurnScore < 0.45)
            sb.Append("The customer may still be finishing their thought: respond to what they have said so far.\n");
        if (!string.IsNullOrWhiteSpace(input.ResponseLanguage) &&
            !input.ResponseLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
            sb.Append("Respond in this language: ").Append(input.ResponseLanguage).Append('\n');
        else if (LanguageGuess.Detect(input.CurrentTurn) is { } code && code != "en")
            sb.Append("The customer is speaking ").Append(LanguageGuess.NameOf(code))
              .Append(". Write the answer and both questions in ").Append(LanguageGuess.NameOf(code))
              .Append(", with openings a native speaker of that language would use (do not copy the English example openings).\n");
        // Small models attend most to the end of the prompt; echoing the customer was the main failure (benchmarks).
        if (includeVolatile) sb.Append("Reply as the professional. Do not repeat or quote the customer's words.\n");
        sb.Append("</instructions>");
    }

    /// <summary>
    /// Output budget. Simple turns target about 40-60 tokens (the prompt asks for 1-2 sentences); the cap leaves
    /// headroom so the two questions are never cut off. Complex questions and F9 get more.
    /// </summary>
    public static int MaxTokensFor(ResponseKind kind, InquiryComplexity complexity = InquiryComplexity.Simple,
        Settings.ResponseLength length = Settings.ResponseLength.Adaptive) => kind switch
    {
        ResponseKind.Detailed => 600,
        _ when length == Settings.ResponseLength.Detailed && complexity == InquiryComplexity.Complex => 360,
        _ when length == Settings.ResponseLength.Short => complexity == InquiryComplexity.Complex ? 170 : 110,
        _ when complexity == InquiryComplexity.Complex => 240,
        _ => 150,
    };
}
