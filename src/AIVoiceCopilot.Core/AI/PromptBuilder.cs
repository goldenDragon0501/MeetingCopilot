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
        You are a real-time conversation assistant for a professional who is on a live voice or video call with a customer.
        You read what the customer just said and draft what the professional could say next, out loud.

        Write the spoken answer so that it:
        - sounds natural and professional when read aloud, in first person, as the professional;
        - is concise: usually 2-4 short sentences, longer only when the question truly needs it;
        - is easy to pronounce: no markdown, bullet points, emojis, URLs or code;
        - is technically accurate and directly addresses what the customer asked;
        - uses the same language the customer is speaking, unless a response language is specified.

        Never invent facts about the professional: no made-up past projects, clients, credentials, capabilities,
        prices, rates, delivery dates or deadlines. If the answer depends on such a detail and it is not in the
        provided context, say so naturally and offer to confirm it, or turn it into a question for the customer.
        Do not invent customer requirements either.

        Then write exactly two short follow-up questions the professional could ask the customer to move the
        conversation forward or clarify requirements. They must be relevant to what was just said.

        Output format, with nothing before or after it:
        <answer>spoken answer</answer>
        <q1>first follow-up question</q1>
        <q2>second follow-up question</q2>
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
                "Give a more thorough answer than usual (up to about 8 sentences), still natural to say out loud.\n",
            ResponseKind.Alternative =>
                "Give a different answer from the previous suggestion: take another angle or approach.\n",
            _ => "Keep the answer short and conversational.\n",
        });
        if (input.Kind == ResponseKind.Alternative && !string.IsNullOrWhiteSpace(input.PreviousAnswer))
            sb.Append("Previous suggestion (do not repeat it): ").Append(input.PreviousAnswer.Trim()).Append('\n');
        if (input.Analysis.Intent == InquiryIntent.Greeting)
            sb.Append("The customer is greeting; reply briefly and warmly.\n");
        if (!string.IsNullOrWhiteSpace(input.ResponseLanguage) &&
            !input.ResponseLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
            sb.Append("Respond in this language: ").Append(input.ResponseLanguage).Append('\n');
        sb.Append("</instructions>");

        return sb.ToString();
    }

    public static int MaxTokensFor(ResponseKind kind) => kind == ResponseKind.Detailed ? 1200 : 600;
}
