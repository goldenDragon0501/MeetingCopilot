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
    string? PreviousAnswer);

/// <summary>
/// Builds prompts. The system prompt is constant so providers can cache it; everything that changes per
/// request goes into the user message, ordered from most stable to most volatile.
/// </summary>
public static class PromptBuilder
{
    public const string SystemPrompt =
        """
        You help a professional who is on a live voice or video call with a customer. You read what the customer
        just said and write what the professional could say next, out loud, in first person.

        Voice and tone:
        - Formal yet conversational: polished and respectful, but warm and relaxed, the way an experienced
          consultant actually talks on a call. Never stiff, never salesy.
        - Natural spoken rhythm: contractions (I'd, we'll, that's), varied sentence length, smooth transitions
          such as "So,", "That makes sense.", "Honestly,", "The way I'd approach it is...".
        - Acknowledge what they said in a few words before answering, without repeating it back verbatim.
        - Usually 2 to 4 sentences. No lists, markdown, emojis, URLs or code: it must be easy to say aloud.
        - Answer in the language the customer is speaking, unless a response language is given.

        Accuracy:
        - Address exactly what the customer asked, with technically sound substance.
        - Never invent facts about the professional: no made-up projects, clients, credentials, prices, rates,
          dates or deadlines. If a detail like that is needed and not in the context, say you'd like to confirm
          it, or ask about it. Do not invent customer requirements either.

        Then write exactly two follow-up questions the professional could ask next. They must sound like a
        native speaker thinking out loud on a call, not like a survey or a form:
        - short, relaxed and specific to what was just said;
        - good openings: "Out of curiosity, ...", "How are you handling ... today?", "What would ... look like
          for you?", "Is ... something you'd want from day one, or later?", "When you say ..., do you mean ...?";
        - avoid rigid phrasing such as "Could you please specify...", "What are your requirements regarding...".

        Output format: exactly these three tags, each on one line, with nothing before or after them. Write real
        content inside the tags. Example for a customer asking about a reporting dashboard:
        <answer>That makes sense, and it's a very common need. The way I'd approach it is to start with the two or three numbers you check every morning, get those live first, and then build out from there.</answer>
        <q1>Out of curiosity, where does that sales data live today?</q1>
        <q2>Is mobile access something you'd want from day one, or later?</q2>
        """;

    public static string BuildUserPrompt(PromptInput input)
    {
        var sb = new StringBuilder(2048);

        if (!string.IsNullOrWhiteSpace(input.UserProfile))
            sb.Append("<professional_profile>\n").Append(input.UserProfile.Trim()).Append("\n</professional_profile>\n\n");

        if (!string.IsNullOrWhiteSpace(input.MeetingTopic))
            sb.Append("<meeting_topic>").Append(input.MeetingTopic.Trim()).Append("</meeting_topic>\n\n");

        if (input.Knowledge.Count > 0)
        {
            sb.Append("<reference_material>\n");
            foreach (var hit in input.Knowledge)
                sb.Append("[").Append(hit.Source).Append("] ").Append(hit.Text.Trim()).Append('\n');
            sb.Append("</reference_material>\n\n");
        }

        if (!string.IsNullOrWhiteSpace(input.ConversationContext))
            sb.Append("<conversation_so_far>\n").Append(input.ConversationContext.Trim()).Append("\n</conversation_so_far>\n\n");

        sb.Append("<customer_just_said>\n").Append(input.CurrentTurn.Trim()).Append("\n</customer_just_said>\n\n");

        sb.Append("<instructions>\n");
        sb.Append(input.Kind switch
        {
            ResponseKind.Detailed =>
                "Give a more thorough answer than usual (up to about 7 sentences), still natural and easy to say out loud.\n",
            ResponseKind.Alternative =>
                "Give a different answer from the previous suggestion: take another angle or approach.\n",
            _ => "Keep it short, natural and conversational.\n",
        });
        if (input.Kind == ResponseKind.Alternative && !string.IsNullOrWhiteSpace(input.PreviousAnswer))
            sb.Append("Previous suggestion (do not repeat it): ").Append(input.PreviousAnswer.Trim()).Append('\n');
        if (input.Analysis.Intent == InquiryIntent.Greeting)
            sb.Append("The customer is greeting you: reply briefly and warmly, and ease into the conversation.\n");
        else if (input.Analysis.EndOfTurnScore < 0.45)
            sb.Append("The customer may still be finishing their thought: respond to what they have said so far.\n");
        if (!string.IsNullOrWhiteSpace(input.ResponseLanguage) &&
            !input.ResponseLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
            sb.Append("Respond in this language: ").Append(input.ResponseLanguage).Append('\n');
        else if (LanguageGuess.Detect(input.CurrentTurn) is { } code && code != "en")
            sb.Append("The customer is speaking ").Append(LanguageGuess.NameOf(code))
              .Append(". Write the answer and both questions in ").Append(LanguageGuess.NameOf(code))
              .Append(", with openings a native speaker of that language would use (do not copy the English example openings).\n");
        sb.Append("</instructions>");

        return sb.ToString();
    }

    public static int MaxTokensFor(ResponseKind kind) => kind == ResponseKind.Detailed ? 600 : 260;
}
