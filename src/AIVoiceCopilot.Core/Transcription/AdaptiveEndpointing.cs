namespace AIVoiceCopilot.Core.Transcription;

/// <summary>
/// Chooses how much silence ends an utterance, from what the speaker has said so far. A finished question or
/// sentence ends after a short pause; a sentence that trails off on "and", "because", "um"... waits longer, so a
/// thinking pause does not cut the customer off.
/// </summary>
public static class AdaptiveEndpointing
{
    private static readonly HashSet<string> Continuers = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "but", "or", "so", "because", "um", "uh", "like", "the", "a", "an", "to", "of", "with", "for", "if", "that", "which",
        "e", "mas", "ou", "então", "porque", "tipo", "o", "um", "uma", "de", "com", "para", "pra", "que",
        "y", "pero", "o", "entonces", "porque", "el", "la", "un", "una", "de", "con", "para", "que", "este", "eh",
    };

    public static int SilenceMs(string textSoFar, int minMs, int maxMs)
    {
        minMs = Math.Max(100, minMs);
        maxMs = Math.Max(minMs, maxMs);
        var t = textSoFar.Trim();
        if (t.Length == 0) return maxMs;

        var last = t.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1].Trim(',', '.', '!', '?', '…', ';', ':', '"').ToLowerInvariant();
        if (t.EndsWith(',') || t.EndsWith('…') || t.EndsWith("...") || Continuers.Contains(last)) return maxMs;
        if (t.EndsWith('?')) return minMs;
        if (t.EndsWith('.') || t.EndsWith('!')) return minMs + (maxMs - minMs) / 3;
        return (minMs + maxMs) / 2;
    }
}
