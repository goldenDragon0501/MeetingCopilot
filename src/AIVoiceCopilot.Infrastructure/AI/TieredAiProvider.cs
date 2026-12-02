using AIVoiceCopilot.Core.AI;

namespace AIVoiceCopilot.Infrastructure.AI;

/// <summary>
/// Sends everyday requests to the local (open) provider and strong-tier requests (complex questions, F9) to an
/// optional cloud provider. The local model stays loaded either way, so switching costs nothing.
/// </summary>
public sealed class TieredAiProvider : IAiProvider, IAsyncDisposable
{
    private readonly IAiProvider _local;
    private readonly IAiProvider _cloud;

    public TieredAiProvider(IAiProvider local, IAiProvider cloud)
    {
        _local = local;
        _cloud = cloud;
    }

    public IAiProvider Local => _local;

    public string Name => $"{_local.Name} + {_cloud.Name} for complex questions";

    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRequest request, CancellationToken cancellationToken) =>
        (request.Tier == ModelTier.Strong ? _cloud : _local).StreamAsync(request, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        foreach (var p in new[] { _local, _cloud })
        {
            if (p is IAsyncDisposable ad) await ad.DisposeAsync();
            else if (p is IDisposable d) d.Dispose();
        }
    }
}
