namespace Raga.Models;

public sealed class IndexProgress
{
    public string Stage { get; init; } = "Idle";
    public int DiscoveredCount { get; init; }
    public int ProcessedCount { get; init; }
    public int RemovedCount { get; init; }
    public int ArtworkCachedCount { get; init; }
    public bool IsScanning { get; init; }
    public string? StatusMessage { get; init; }
}
