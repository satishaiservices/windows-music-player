using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using Raga.Models;
using Raga.Services;

namespace Raga.ViewModels;

public sealed class TrackViewModel : INotifyPropertyChanged
{
    private readonly ArtworkCacheService _artworkCache;
    private BitmapImage? _thumbnail;
    private bool _thumbnailAttempted;
    private bool _isFavorite;

    public TrackViewModel(TrackRecord record, ArtworkCacheService artworkCache)
    {
        Record = record;
        _artworkCache = artworkCache;
        _isFavorite = record.IsFavorite;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public TrackRecord Record { get; }
    public long Id => Record.Id;
    public string FilePath => Record.FilePath;
    public string Title => string.IsNullOrWhiteSpace(Record.Title) ? "Unknown Title" : Record.Title;
    public string Artist => string.IsNullOrWhiteSpace(Record.Artist) ? "Unknown Artist" : Record.Artist;
    public string Album => string.IsNullOrWhiteSpace(Record.Album) ? "Unknown Album" : Record.Album;
    public string YearDisplay => Record.Year.HasValue && Record.Year.Value > 0 ? Record.Year.Value.ToString() : "—";

    public string DurationDisplay
    {
        get
        {
            var ts = TimeSpan.FromMilliseconds(Math.Max(0, Record.DurationMs));
            return ts.TotalHours >= 1
                ? ts.ToString(@"h\:mm\:ss")
                : ts.ToString(@"m\:ss");
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                Record.IsFavorite = value;
                OnPropertyChanged();
            }
        }
    }

    public BitmapImage? Thumbnail
    {
        get
        {
            if (!_thumbnailAttempted)
            {
                _thumbnailAttempted = true;
                _thumbnail = _artworkCache.LoadCachedBitmap(Record.FilePath);
            }
            return _thumbnail;
        }
    }

    public void RefreshThumbnail()
    {
        _thumbnailAttempted = false;
        _thumbnail = null;
        OnPropertyChanged(nameof(Thumbnail));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
