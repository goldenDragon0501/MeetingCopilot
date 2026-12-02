using System.Globalization;
using System.Text;

namespace AIVoiceCopilot.Core.Text;

/// <summary>Allocation-conscious text helpers used by duplicate detection and turn analysis.</summary>
public static class TextNormalizer
{
    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "um", "uh", "erm", "hmm", "mm", "ah", "eh", "like", "okay", "ok", "yeah", "so", "well",
        "right", "you", "know", "i", "mean", "just", "basically", "actually", "the", "a", "an",
        "and", "or", "but", "to", "of", "is", "it", "that", "this", "in", "on", "for", "be",
        // Spanish / Portuguese fillers and stop words
        "eh", "este", "bueno", "pues", "o", "y", "e", "el", "la", "de", "que", "en", "né", "tipo",
    };

    /// <summary>Lower-cases, strips punctuation and diacritics, and collapses whitespace.</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    public static string[] Tokenize(string text) =>
        Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static bool IsFiller(string normalizedToken) => Fillers.Contains(normalizedToken);

    public static int CountContentTokens(IEnumerable<string> normalizedTokens) =>
        normalizedTokens.Count(t => !IsFiller(t));

    public static int WordCount(string text)
    {
        var count = 0;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) inWord = false;
            else if (!inWord) { inWord = true; count++; }
        }
        return count;
    }

    /// <summary>Token-set Jaccard similarity of two strings (0..1), optionally over content words only.</summary>
    public static double Similarity(string a, string b, bool contentWordsOnly = false)
    {
        var ta = new HashSet<string>(Tokenize(a).Where(t => !contentWordsOnly || !IsFiller(t)), StringComparer.Ordinal);
        var tb = new HashSet<string>(Tokenize(b).Where(t => !contentWordsOnly || !IsFiller(t)), StringComparer.Ordinal);
        if (ta.Count == 0 && tb.Count == 0) return 1.0;
        if (ta.Count == 0 || tb.Count == 0) return 0.0;
        var intersection = ta.Count(tb.Contains);
        return (double)intersection / (ta.Count + tb.Count - intersection);
    }

    /// <summary>
    /// Returns the content tokens present in <paramref name="newer"/> that are not accounted for in
    /// <paramref name="older"/> (multiset difference), ignoring filler words.
    /// </summary>
    public static List<string> NewContentTokens(string older, string newer)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in Tokenize(older)) counts[t] = counts.GetValueOrDefault(t) + 1;

        var result = new List<string>();
        foreach (var t in Tokenize(newer))
        {
            if (counts.TryGetValue(t, out var c) && c > 0) { counts[t] = c - 1; continue; }
            if (!IsFiller(t)) result.Add(t);
        }
        return result;
    }
}
