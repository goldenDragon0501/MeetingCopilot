using System.Runtime.CompilerServices;
using AIVoiceCopilot.Core.AI;

namespace AIVoiceCopilot.Infrastructure.AI;

/// <summary>
/// AI provider backed by the built-in local engine. <see cref="AiRequest.Model"/> is a GGUF file name; the matching
/// llama.cpp server is started on first use and kept warm for the rest of the session.
/// </summary>
public sealed class LocalEngineProvider : IAiProvider, IAsyncDisposable
{
    private readonly LocalLlmEngine _engine;
    private readonly AiSettings _settings;
    private readonly Dictionary<string, OpenAiCompatibleProvider> _clients = new(StringComparer.OrdinalIgnoreCase);

    public LocalEngineProvider(LocalLlmEngine engine, AiSettings settings)
    {
        _engine = engine;
        _settings = settings;
    }

    public string Name => "Local open model (llama.cpp)";

    /// <summary>Loads the fast model ahead of the first question so the first answer is not delayed by model loading.</summary>
    public Task WarmUpAsync(CancellationToken ct) => _engine.EnsureStartedAsync(_settings.LocalFastModelFile, ct);

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var baseUrl = await _engine.EnsureStartedAsync(request.Model, ct);
        OpenAiCompatibleProvider client;
        lock (_clients)
        {
            if (!_clients.TryGetValue(baseUrl, out client!))
                _clients[baseUrl] = client = new OpenAiCompatibleProvider(null, baseUrl, options: new OpenAiCompatibleOptions
                {
                    Name = Name, Temperature = _settings.Temperature, LlamaCppExtensions = true, DisableThinkingHint = false,
                });
        }
        await foreach (var ev in client.StreamAsync(request, ct).WithCancellation(ct))
            yield return ev;
    }

    public async ValueTask DisposeAsync()
    {
        lock (_clients)
        {
            foreach (var c in _clients.Values) c.Dispose();
            _clients.Clear();
        }
        await _engine.DisposeAsync();
    }
}
