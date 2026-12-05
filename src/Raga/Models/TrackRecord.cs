namespace Raga.Models;

public sealed class TrackRecord
{
    public long Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public int? Year { get; set; }
    public long DurationMs { get; set; }
    public bool IsFavorite { get; set; }
    public long DateAdded { get; set; }
    public long LastModifiedTicks { get; set; }
}
