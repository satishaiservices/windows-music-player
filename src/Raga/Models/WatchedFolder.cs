namespace Raga.Models;

public sealed class WatchedFolder
{
    public long Id { get; set; }
    public string FolderPath { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}
