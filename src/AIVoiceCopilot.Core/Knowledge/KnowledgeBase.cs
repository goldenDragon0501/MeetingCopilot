using AIVoiceCopilot.Core.Text;

namespace AIVoiceCopilot.Core.Knowledge;

public sealed record KnowledgeHit(string Source, string Text, double Score);

/// <summary>
/// Small in-memory BM25 index over local project documents (.md/.txt). Search is microseconds for typical
/// document sets, so it runs predictively on interim transcript text without affecting latency.
/// </summary>
public sealed class KnowledgeBase
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    private sealed record Chunk(string Source, string Text, Dictionary<string, int> Tf, int Length);

    private readonly List<Chunk> _chunks = new();
    private readonly Dictionary<string, int> _df = new(StringComparer.Ordinal);
    private double _avgLength;

    public int ChunkCount => _chunks.Count;

    public static KnowledgeBase LoadFolder(string folder, int chunkChars = 700)
    {
        var kb = new KnowledgeBase();
        if (!Directory.Exists(folder)) return kb;
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                                 f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            var info = new FileInfo(file);
            if (info.Length > 2_000_000) continue; // skip very large files
            kb.AddDocument(Path.GetFileName(file), File.ReadAllText(file), chunkChars);
        }
        return kb;
    }

    public void AddDocument(string source, string content, int chunkChars = 700)
    {
        foreach (var piece in ChunkText(content, chunkChars))
        {
            var tokens = TextNormalizer.Tokenize(piece).Where(t => !TextNormalizer.IsFiller(t) && t.Length > 1).ToArray();
            if (tokens.Length == 0) continue;
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in tokens) tf[t] = tf.GetValueOrDefault(t) + 1;
            foreach (var t in tf.Keys) _df[t] = _df.GetValueOrDefault(t) + 1;
            _chunks.Add(new Chunk(source, piece, tf, tokens.Length));
        }
        _avgLength = _chunks.Count == 0 ? 0 : _chunks.Average(c => c.Length);
    }

    public IReadOnlyList<KnowledgeHit> Search(string query, int top = 3, double minScore = 1.0)
    {
        if (_chunks.Count == 0 || string.IsNullOrWhiteSpace(query)) return Array.Empty<KnowledgeHit>();
        var terms = TextNormalizer.Tokenize(query).Where(t => !TextNormalizer.IsFiller(t) && t.Length > 1).Distinct().ToArray();
        if (terms.Length == 0) return Array.Empty<KnowledgeHit>();

        var n = _chunks.Count;
        var results = new List<KnowledgeHit>();
        foreach (var c in _chunks)
        {
            double score = 0;
            foreach (var term in terms)
            {
                if (!c.Tf.TryGetValue(term, out var f)) continue;
                var df = _df[term];
                var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                score += idf * (f * (K1 + 1)) / (f + K1 * (1 - B + B * c.Length / _avgLength));
            }
            if (score >= minScore) results.Add(new KnowledgeHit(c.Source, c.Text, score));
        }
        return results.OrderByDescending(r => r.Score).Take(top).ToArray();
    }

    private static IEnumerable<string> ChunkText(string content, int chunkChars)
    {
        var paragraphs = content.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var current = new System.Text.StringBuilder();
        foreach (var p in paragraphs)
        {
            if (current.Length + p.Length > chunkChars && current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
            }
            if (p.Length > chunkChars)
            {
                for (var i = 0; i < p.Length; i += chunkChars)
                    yield return p.Substring(i, Math.Min(chunkChars, p.Length - i));
                continue;
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(p.Trim());
        }
        if (current.Length > 0) yield return current.ToString();
    }
}
