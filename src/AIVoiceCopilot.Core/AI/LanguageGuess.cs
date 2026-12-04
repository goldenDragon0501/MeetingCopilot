using System.Text.RegularExpressions;

namespace AIVoiceCopilot.Core.AI;

/// <summary>
/// Fast word-frequency guess of the customer's language (English, Portuguese, Spanish). Small local models often
/// answer in English when the customer speaks another language; naming the language explicitly in the prompt fixes
/// that (measured: 9/24 → see docs/benchmarks). Returns null when the text is too short or ambiguous.
/// </summary>
public static partial class LanguageGuess
{
    private static readonly string[] En = { "the", "and", "you", "to", "is", "that", "we", "it", "of", "for", "with", "i", "are", "what", "how", "our", "can", "do", "this", "would" };
    private static readonly string[] Pt = { "você", "não", "isso", "é", "nós", "também", "então", "uma", "um", "nosso", "nossa", "a gente", "pra", "com", "qual", "quanto", "obrigado", "obrigada", "tudo", "bem", "aplicativo", "precisamos", "do", "da", "os", "ao", "seria", "na", "em", "mais", "mas", "dá", "tem", "têm", "nossas", "nossos", "vocês", "são", "pro", "dos", "das", "tá", "ou", "hoje", "gente", "fica", "ficam", "umas", "uns", "muito", "agora", "quer", "precisa", "assina", "quando", "estava" };
    private static readonly string[] Es = { "usted", "eso", "también", "entonces", "el", "y", "muy", "lo", "una", "un", "nuestro", "nuestra", "nos", "con", "cuál", "cuánto", "gracias", "qué", "cómo", "queremos", "necesitamos", "del", "los", "las", "al", "sería", "hola", "la", "es", "en", "si", "pero", "ahora", "puedes", "tiene", "unos", "unas", "bueno", "quizá", "cuando", "nuestras", "nuestros", "después", "estábamos", "sea", "casi", "pesan", "sube", "versión", "verdad", "mucho" };

    [GeneratedRegex(@"[^\p{L}\s]")]
    private static partial Regex NonLetters();

    public static string? Detect(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = " " + NonLetters().Replace(text.ToLowerInvariant(), " ") + " ";
        t = Regex.Replace(t, @"\s+", " ");
        int Count(string[] words) => words.Sum(w => CountOf(t, " " + w + " "));
        int en = Count(En), pt = Count(Pt), es = Count(Es);
        // Distinctive characters.
        if (t.Contains('ã') || t.Contains('õ') || t.Contains('ç')) pt += 2;
        if (t.Contains('ñ') || text.Contains('¿') || text.Contains('¡')) es += 2;
        if (t.Contains("ção") || t.Contains("ções") || t.Contains('ê') || t.Contains('ô')) pt += 1;
        if (t.Contains("ción ") || t.Contains("ciones ")) es += 1;
        var max = Math.Max(en, Math.Max(pt, es));
        // One marker word is enough when no other language has any (short turns: "Você assina contrato…").
        if (max < 1) return null;
        var ties = (en == max ? 1 : 0) + (pt == max ? 1 : 0) + (es == max ? 1 : 0);
        if (ties > 1) return null;
        return max == en ? "en" : max == pt ? "pt" : "es";
    }

    public static string NameOf(string code) => code switch
    {
        "en" => "English",
        "pt" => "Portuguese",
        "es" => "Spanish",
        _ => code,
    };

    private static int CountOf(string haystack, string needle)
    {
        int n = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length - 1; }
        return n;
    }
}
