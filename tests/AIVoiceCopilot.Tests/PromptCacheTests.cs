using AIVoiceCopilot.Core.AI;
using AIVoiceCopilot.Core.Knowledge;
using AIVoiceCopilot.Core.Prediction;
using AIVoiceCopilot.Infrastructure.AI;

namespace AIVoiceCopilot.Tests;

public class PromptCacheTests
{
    private static string Build(string turn, bool before = true) =>
        PromptBuilder.BuildUserPrompt(new PromptInput(turn, TurnAnalyzer.Analyze(turn, 900, true), ResponseKind.Standard,
            "First call", "Full-stack developer", "auto", "Earlier: they asked about hosting.", Array.Empty<KnowledgeHit>(), null)
        { InstructionsBeforeTurn = before });

    private static int CommonPrefix(string a, string b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
        return n;
    }

    [Fact]
    public void Restarted_draft_shares_the_prompt_up_to_the_new_words()
    {
        const string earlier = "We need a dashboard that shows real-time sales from our Shopify store";
        var a = Build(earlier);
        var b = Build(earlier + ", and also inventory levels per warehouse. How long would it take?");

        // Everything up to the end of the earlier words is identical, so the engine's prompt cache covers it.
        var turnEnd = a.IndexOf(earlier, StringComparison.Ordinal) + earlier.Length;
        Assert.True(CommonPrefix(a, b) >= turnEnd);
        // After the turn only the closing tag and a one-line reminder remain to be re-read.
        Assert.True(a.Length - turnEnd < 110, $"tail after the turn: {a.Length - turnEnd} chars");
    }

    [Fact]
    public void Instructions_come_before_the_turn_and_the_echo_reminder_stays_last()
    {
        var p = Build("Could you also look after our hosting?");
        Assert.True(p.IndexOf("<instructions>", StringComparison.Ordinal) < p.IndexOf("<customer_just_said>", StringComparison.Ordinal));
        Assert.EndsWith("without repeating their words.", p);
        Assert.True(p.IndexOf("<conversation_so_far>", StringComparison.Ordinal) < p.IndexOf("<instructions>", StringComparison.Ordinal));
    }

    [Fact]
    public void Legacy_order_is_still_available_for_benchmarks()
    {
        var p = Build("Could you also look after our hosting?", before: false);
        Assert.True(p.IndexOf("<customer_just_said>", StringComparison.Ordinal) < p.IndexOf("<instructions>", StringComparison.Ordinal));
        Assert.EndsWith("</instructions>", p);
    }

    [Fact]
    public void Non_english_turn_keeps_its_language_instruction_before_the_turn()
    {
        var p = Build("Precisamos integrar o nosso ERP com a loja virtual para sincronizar o estoque automaticamente.");
        var lang = p.IndexOf("Portuguese", StringComparison.Ordinal);
        Assert.True(lang > 0 && lang < p.IndexOf("<customer_just_said>", StringComparison.Ordinal));
    }

    [Fact]
    public void Compact_grammar_bounds_punctuation_inside_words()
    {
        // 0.4 allowed "Maps,IFTTT,IFTTT,…" as one unbounded word; 0.5 caps joiners per word.
        Assert.Contains("(joiner wchar+){0,3}", OpenAiCompatibleProvider.CompactGrammar);
        Assert.DoesNotContain("[^\\n<>\\- ]+", OpenAiCompatibleProvider.CompactGrammar);
        Assert.Contains("[^\\n<>\\- ]+", OpenAiCompatibleProvider.LegacyCompactGrammar);
    }
}
