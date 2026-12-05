using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Raga.Models;
using Raga.Services;

namespace Raga.ViewModels;

public enum LibrarySection
{
    Library,
    Equalizer,
    Folders
}

public sealed record SortOptionItem(TrackSortOption Option, string DisplayName);
public sealed record ThemeFamilyItem(ThemeFamily Family, string DisplayName);

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly string[] AlphabetKeys =
    [
        "#", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"
    ];

    private readonly LibraryDatabase _database;
    private readonly FolderManagerService _folderManager;
    private readonly LibraryIndexerService _indexer;
    private readonly ArtworkCacheService _artworkCache;
    private readonly AudioPlaybackService _playback;
    private readonly EqualizerService _equalizer;
    private readonly PlaybackQueueService _queue;
    private readonly AppSettingsService _settingsService;
    private readonly ThemeManagerService _themeManager;
    private readonly SmtcService _smtc;
    private readonly TrayIconService _trayIcon;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _searchCts;
    private Dictionary<string, TrackViewModel> _trackLookup = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _alphabetFirstIndex = new(StringComparer.Ordinal);

    private LibrarySection _activeSection = LibrarySection.Library;
    private string _searchQuery = string.Empty;
    private TrackSortOption _selectedSortOption;
    private ThemeFamily _selectedThemeFamily;
    private string _statusMessage = "Initializing Raga library...";
    private bool _isScanning;
    private int _trackCount;
    private TrackViewModel? _selectedTrack;
    private TrackViewModel? _currentPlayingTrack;
    private BitmapImage? _nowPlayingArtwork;
    private bool _isPlaying;
    private long _playbackPositionMs;
    private long _playbackDurationMs = 1000;
    private bool _isSeeking;
    private double _volume;
    private bool _isShuffleEnabled;
    private RepeatMode _repeatMode;
    private bool _isEqualizerEnabled;
    private string _selectedEqualizerPreset = "Flat";
    private bool _suppressPresetApply;

    public MainViewModel(
        LibraryDatabase database,
        FolderManagerService folderManager,
        LibraryIndexerService indexer,
        ArtworkCacheService artworkCache,
        AudioPlaybackService playback,
        EqualizerService equalizer,
        PlaybackQueueService queue,
        AppSettingsService settingsService,
        ThemeManagerService themeManager,
        SmtcService smtc,
        TrayIconService trayIcon)
    {
        _database = database;
        _folderManager = folderManager;
        _indexer = indexer;
        _artworkCache = artworkCache;
        _playback = playback;
        _equalizer = equalizer;
        _queue = queue;
        _settingsService = settingsService;
        _themeManager = themeManager;
        _smtc = smtc;
        _trayIcon = trayIcon;

        Tracks = new RangeObservableCollection<TrackViewModel>();
        WatchedFolders = new ObservableCollection<WatchedFolder>();
        SortOptions = TrackSortOptions.All.Select(static x => new SortOptionItem(x.Option, x.DisplayName)).ToList();
        ThemeOptions = RagaThemes.Pairs.Select(static p => new ThemeFamilyItem(p.Family, p.DisplayName)).ToList();

        RagaSettings savedSettings = _settingsService.Load();
        _volume = savedSettings.Volume;
        _playback.Volume = _volume;

        _isShuffleEnabled = savedSettings.IsShuffleEnabled;
        _queue.SetShuffle(_isShuffleEnabled);

        _repeatMode = savedSettings.RepeatMode;
        _queue.SetRepeatMode(_repeatMode);

        _selectedSortOption = savedSettings.SortOption;
        _selectedThemeFamily = _themeManager.CurrentThemeFamily;

        _isEqualizerEnabled = _equalizer.IsEnabled;
        _selectedEqualizerPreset = _equalizer.SelectedPreset;

        EqualizerPresetNames =
        [
            .. EqualizerPresets.BuiltInPresets.Select(static p => p.Name),
            EqualizerPresets.CustomPresetName
        ];

        IReadOnlyList<double> initialGains = _equalizer.GetBandGains();
        var bands = new List<EqualizerBandViewModel>(EqualizerPresets.BandLabels.Length);
        for (int i = 0; i < EqualizerPresets.BandLabels.Length; i++)
        {
            bands.Add(new EqualizerBandViewModel(
                i,
                EqualizerPresets.BandLabels[i],
                initialGains[i],
                OnEqualizerBandSliderChanged));
        }
        EqualizerBands = new ObservableCollection<EqualizerBandViewModel>(bands);

        ShowLibraryCommand = new AsyncRelayCommand(_ => SwitchSectionAsync(LibrarySection.Library));
        ToggleEqualizerViewCommand = new AsyncRelayCommand(_ =>
            SwitchSectionAsync(ActiveSection == LibrarySection.Equalizer ? LibrarySection.Library : LibrarySection.Equalizer));
        ToggleFoldersViewCommand = new AsyncRelayCommand(_ =>
            SwitchSectionAsync(ActiveSection == LibrarySection.Folders ? LibrarySection.Library : LibrarySection.Folders));

        ClearSearchCommand = new RelayCommand(_ => SearchQuery = string.Empty);
        ToggleDayNightCommand = new RelayCommand(_ => _themeManager.ToggleDayNightManualOverride());
        EnableAutoThemeCommand = new RelayCommand(_ => _themeManager.SetAutoScheduleEnabled());

        AddFolderCommand = new AsyncRelayCommand(_ => AddFolderAsync());
        RemoveFolderCommand = new AsyncRelayCommand(p => RemoveFolderAsync(p as WatchedFolder));
        RescanLibraryCommand = new AsyncRelayCommand(_ => StartScanAsync());

        ToggleFavoriteCommand = new AsyncRelayCommand(p => ToggleFavoriteAsync(p as TrackViewModel));
        ToggleCurrentFavoriteCommand = new AsyncRelayCommand(
            _ => ToggleFavoriteAsync(CurrentPlayingTrack),
            _ => CurrentPlayingTrack is not null);

        PlayTrackCommand = new RelayCommand(p => PlayTrackFromUserSelection(p as TrackViewModel));
        TogglePlayPauseCommand = new RelayCommand(_ => HandleTogglePlayPause());
        NextTrackCommand = new RelayCommand(_ => PlayNextTrack(isAutoAdvance: false), _ => _queue.Count > 0 || Tracks.Count > 0);
        PreviousTrackCommand = new RelayCommand(_ => PlayPreviousTrack(), _ => _queue.Count > 0 || Tracks.Count > 0);
        FirstTrackCommand = new RelayCommand(_ => PlayFirstTrack(), _ => _queue.Count > 0 || Tracks.Count > 0);
        LastTrackCommand = new RelayCommand(_ => PlayLastTrack(), _ => _queue.Count > 0 || Tracks.Count > 0);

        ToggleShuffleCommand = new RelayCommand(_ => ToggleShuffle());
        CycleRepeatCommand = new RelayCommand(_ => CycleRepeatMode());
        ResetEqualizerCommand = new RelayCommand(_ => ApplyEqualizerPreset("Flat"));

        _themeManager.ThemeChanged += (_, _) => DispatchToUi(() =>
        {
            OnPropertyChanged(nameof(CurrentIsNight));
            OnPropertyChanged(nameof(IsAutoThemeSchedule));
            OnPropertyChanged(nameof(DayNightButtonGlyph));
            OnPropertyChanged(nameof(DayNightStatusLabel));
            OnPropertyChanged(nameof(ThemeModeTooltip));
        });

        _indexer.ProgressChanged += OnIndexerProgressChanged;
        _indexer.StageOneCompleted += OnIndexerStageOneCompleted;
        _indexer.ArtworkCached += OnArtworkCached;

        _playback.PlaybackStateChanged += OnPlaybackStateChanged;
        _playback.PositionMsChanged += OnPlaybackPositionMsChanged;
        _playback.TrackEnded += (_, _) => DispatchToUi(() => PlayNextTrack(isAutoAdvance: true));
        _playback.PlaybackFailed += (_, msg) => DispatchToUi(() => StatusMessage = msg);

        _smtc.PlayRequested += (_, _) => DispatchToUi(() =>
        {
            if (CurrentPlayingTrack is null && Tracks.Count > 0)
            {
                PlayFirstTrack();
            }
            else
            {
                _playback.Resume();
            }
        });
        _smtc.PauseRequested += (_, _) => DispatchToUi(() => _playback.Pause());
        _smtc.NextRequested += (_, _) => DispatchToUi(() => PlayNextTrack(isAutoAdvance: false));
        _smtc.PreviousRequested += (_, _) => DispatchToUi(() => PlayPreviousTrack());
        _smtc.StopRequested += (_, _) => DispatchToUi(() => _playback.Stop());

        _trayIcon.PlayPauseRequested += (_, _) => DispatchToUi(HandleTogglePlayPause);
        _trayIcon.NextRequested += (_, _) => DispatchToUi(() => PlayNextTrack(isAutoAdvance: false));
        _trayIcon.PreviousRequested += (_, _) => DispatchToUi(() => PlayPreviousTrack());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RangeObservableCollection<TrackViewModel> Tracks { get; }
    public ObservableCollection<WatchedFolder> WatchedFolders { get; }
    public ObservableCollection<EqualizerBandViewModel> EqualizerBands { get; }
    public IReadOnlyList<string> EqualizerPresetNames { get; }
    public IReadOnlyList<SortOptionItem> SortOptions { get; }
    public IReadOnlyList<ThemeFamilyItem> ThemeOptions { get; }
    public IReadOnlyList<string> AlphabetRailLetters => AlphabetKeys;

    public AsyncRelayCommand ShowLibraryCommand { get; }
    public AsyncRelayCommand ToggleEqualizerViewCommand { get; }
    public AsyncRelayCommand ToggleFoldersViewCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand ToggleDayNightCommand { get; }
    public RelayCommand EnableAutoThemeCommand { get; }
    public AsyncRelayCommand AddFolderCommand { get; }
    public AsyncRelayCommand RemoveFolderCommand { get; }
    public AsyncRelayCommand RescanLibraryCommand { get; }
    public AsyncRelayCommand ToggleFavoriteCommand { get; }
    public AsyncRelayCommand ToggleCurrentFavoriteCommand { get; }
    public RelayCommand PlayTrackCommand { get; }
    public RelayCommand TogglePlayPauseCommand { get; }
    public RelayCommand NextTrackCommand { get; }
    public RelayCommand PreviousTrackCommand { get; }
    public RelayCommand FirstTrackCommand { get; }
    public RelayCommand LastTrackCommand { get; }
    public RelayCommand ToggleShuffleCommand { get; }
    public RelayCommand CycleRepeatCommand { get; }
    public RelayCommand ResetEqualizerCommand { get; }

    public ImageSource TaskbarPrevIcon => TaskbarButtonIcons.Previous;
    public ImageSource TaskbarNextIcon => TaskbarButtonIcons.Next;
    public ImageSource PlayPauseTaskbarIcon => IsPlaying ? TaskbarButtonIcons.Pause : TaskbarButtonIcons.Play;
    public string PlayPauseTaskbarTooltip => IsPlaying ? "Pause" : "Play";

    public LibrarySection ActiveSection
    {
        get => _activeSection;
        private set
        {
            if (_activeSection != value)
            {
                _activeSection = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsLibraryViewVisible));
                OnPropertyChanged(nameof(IsEqualizerViewVisible));
                OnPropertyChanged(nameof(IsFoldersViewVisible));
            }
        }
    }

    public bool IsLibraryViewVisible => ActiveSection == LibrarySection.Library;
    public bool IsEqualizerViewVisible => ActiveSection == LibrarySection.Equalizer;
    public bool IsFoldersViewVisible => ActiveSection == LibrarySection.Folders;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (!string.Equals(_searchQuery, value, StringComparison.Ordinal))
            {
                _searchQuery = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSearchQuery));
                DebounceSearchReload();
            }
        }
    }

    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);

    public TrackSortOption SelectedSortOption
    {
        get => _selectedSortOption;
        set
        {
            if (_selectedSortOption != value)
            {
                _selectedSortOption = value;
                OnPropertyChanged();
                PersistSortOption();
                if (ActiveSection != LibrarySection.Library)
                {
                    ActiveSection = LibrarySection.Library;
                }
                _ = ReloadTracksAsync();
            }
        }
    }

    public ThemeFamily SelectedThemeFamily
    {
        get => _selectedThemeFamily;
        set
        {
            if (_selectedThemeFamily != value)
            {
                _selectedThemeFamily = value;
                OnPropertyChanged();
                _themeManager.SetThemeFamily(value);
            }
        }
    }

    public bool CurrentIsNight => _themeManager.CurrentIsNight;
    public bool IsAutoThemeSchedule => !_themeManager.IsManualOverride;
    public string DayNightButtonGlyph => CurrentIsNight ? "\uE708" : "\uE706";
    public string DayNightStatusLabel => CurrentIsNight ? "Night" : "Day";
    public string ThemeModeTooltip => _themeManager.IsManualOverride
        ? $"Manual {_themeManager.CurrentPalette.DisplayName} (click to switch Day/Night, or click Auto)"
        : $"Auto Schedule (06:00 Day / 18:00 Night): {_themeManager.CurrentPalette.DisplayName}";

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (!string.Equals(_statusMessage, value, StringComparison.Ordinal))
            {
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (_isScanning != value)
            {
                _isScanning = value;
                OnPropertyChanged();
            }
        }
    }

    public int TrackCount
    {
        get => _trackCount;
        private set
        {
            if (_trackCount != value)
            {
                _trackCount = value;
                OnPropertyChanged();
            }
        }
    }

    public TrackViewModel? SelectedTrack
    {
        get => _selectedTrack;
        set
        {
            if (!ReferenceEquals(_selectedTrack, value))
            {
                _selectedTrack = value;
                OnPropertyChanged();
            }
        }
    }

    public TrackViewModel? CurrentPlayingTrack
    {
        get => _currentPlayingTrack;
        private set
        {
            if (!ReferenceEquals(_currentPlayingTrack, value))
            {
                _currentPlayingTrack = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NowPlayingTitle));
                OnPropertyChanged(nameof(NowPlayingSubtitle));
                OnPropertyChanged(nameof(IsCurrentTrackFavorite));
                NowPlayingArtwork = value?.Thumbnail;
                ToggleCurrentFavoriteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsCurrentTrackFavorite => CurrentPlayingTrack?.IsFavorite ?? false;

    public string NowPlayingTitle => CurrentPlayingTrack?.Title ?? "Nothing Playing";

    public string NowPlayingSubtitle => CurrentPlayingTrack is null
        ? "Select a track to start offline playback"
        : $"{CurrentPlayingTrack.Artist} • {CurrentPlayingTrack.Album}";

    public BitmapImage? NowPlayingArtwork
    {
        get => _nowPlayingArtwork;
        private set
        {
            if (!ReferenceEquals(_nowPlayingArtwork, value))
            {
                _nowPlayingArtwork = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (_isPlaying != value)
            {
                _isPlaying = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlayPauseGlyph));
                OnPropertyChanged(nameof(PlayPauseTaskbarIcon));
                OnPropertyChanged(nameof(PlayPauseTaskbarTooltip));
            }
        }
    }

    public string PlayPauseGlyph => IsPlaying ? "\uE769" : "\uE768";

    public long PlaybackPositionMs
    {
        get => _playbackPositionMs;
        set
        {
            long clamped = Math.Clamp(value, 0, Math.Max(1, _playbackDurationMs));
            if (_playbackPositionMs != clamped)
            {
                _playbackPositionMs = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlaybackPositionDisplay));
            }
        }
    }

    public long PlaybackDurationMs
    {
        get => _playbackDurationMs;
        private set
        {
            long clamped = Math.Max(1, value);
            if (_playbackDurationMs != clamped)
            {
                _playbackDurationMs = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlaybackDurationDisplay));
            }
        }
    }

    public string PlaybackPositionDisplay => FormatMilliseconds(PlaybackPositionMs);
    public string PlaybackDurationDisplay => FormatMilliseconds(CurrentPlayingTrack is null ? 0 : PlaybackDurationMs);

    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_volume - clamped) > 0.001)
            {
                _volume = clamped;
                _playback.Volume = clamped;
                OnPropertyChanged();
                PersistPlaybackPreferences();
            }
        }
    }

    public bool IsShuffleEnabled
    {
        get => _isShuffleEnabled;
        private set
        {
            if (_isShuffleEnabled != value)
            {
                _isShuffleEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public RepeatMode RepeatMode
    {
        get => _repeatMode;
        private set
        {
            if (_repeatMode != value)
            {
                _repeatMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RepeatGlyph));
                OnPropertyChanged(nameof(RepeatLabel));
                OnPropertyChanged(nameof(IsRepeatActive));
            }
        }
    }

    public bool IsRepeatActive => RepeatMode != RepeatMode.Off;
    public string RepeatGlyph => RepeatMode == RepeatMode.One ? "\uE8ED" : "\uE8EE";

    public string RepeatLabel => RepeatMode switch
    {
        RepeatMode.All => "All",
        RepeatMode.One => "1",
        _ => "Off"
    };

    public bool IsEqualizerEnabled
    {
        get => _isEqualizerEnabled;
        set
        {
            if (_isEqualizerEnabled != value)
            {
                _isEqualizerEnabled = value;
                _equalizer.SetEnabled(value);
                OnPropertyChanged();
            }
        }
    }

    public string SelectedEqualizerPreset
    {
        get => _selectedEqualizerPreset;
        set
        {
            if (!string.Equals(_selectedEqualizerPreset, value, StringComparison.Ordinal))
            {
                _selectedEqualizerPreset = value;
                OnPropertyChanged();
                if (!_suppressPresetApply && !string.Equals(value, EqualizerPresets.CustomPresetName, StringComparison.Ordinal))
                {
                    ApplyEqualizerPreset(value);
                }
            }
        }
    }

    public async Task InitializeAsync()
    {
        _smtc.Initialize();
        await ReloadWatchedFoldersAsync();
        await ReloadTracksAsync();
        await StartScanAsync();
    }

    public (int Index, TrackViewModel? Track) FindJumpTargetForAlphabetKey(string key)
    {
        if (Tracks.Count == 0 || string.IsNullOrWhiteSpace(key))
        {
            return (-1, null);
        }

        if (_alphabetFirstIndex.TryGetValue(key, out int exactIdx) && exactIdx >= 0 && exactIdx < Tracks.Count)
        {
            return (exactIdx, Tracks[exactIdx]);
        }

        int keyPos = Array.IndexOf(AlphabetKeys, key);
        if (keyPos >= 0)
        {
            for (int offset = 1; offset < AlphabetKeys.Length; offset++)
            {
                int forward = keyPos + offset;
                if (forward < AlphabetKeys.Length && _alphabetFirstIndex.TryGetValue(AlphabetKeys[forward], out int fwdIdx))
                {
                    return (fwdIdx, Tracks[fwdIdx]);
                }
            }
            for (int offset = 1; offset < AlphabetKeys.Length; offset++)
            {
                int backward = keyPos - offset;
                if (backward >= 0 && _alphabetFirstIndex.TryGetValue(AlphabetKeys[backward], out int backIdx))
                {
                    return (backIdx, Tracks[backIdx]);
                }
            }
        }

        return (0, Tracks[0]);
    }

    public void BeginSeek() => _isSeeking = true;

    public void CommitSeek(double targetPositionMs)
    {
        _isSeeking = false;
        long clamped = _playback.SeekMs((long)Math.Round(targetPositionMs));
        PlaybackPositionMs = clamped;
    }

    public void ScrubRelativeMs(long deltaMs)
    {
        if (CurrentPlayingTrack is null)
        {
            return;
        }

        long newPos = _playback.SeekRelativeMs(deltaMs);
        PlaybackPositionMs = newPos;
    }

    public void PlayNextTrack(bool isAutoAdvance)
    {
        EnsureQueuePopulated();
        TrackRecord? next = _queue.MoveNext(isAutoAdvance);
        if (next is not null)
        {
            StartPlaybackForRecord(next);
        }
        else if (isAutoAdvance)
        {
            _playback.Stop();
            _smtc.UpdatePlaybackState(isPlaying: false, hasTrack: CurrentPlayingTrack is not null);
            _trayIcon.UpdatePlaybackState(isPlaying: false, CurrentPlayingTrack?.Title);
        }
    }

    public void PlayPreviousTrack()
    {
        EnsureQueuePopulated();
        TrackRecord? prev = _queue.MovePrevious();
        if (prev is not null)
        {
            StartPlaybackForRecord(prev);
        }
    }

    public void PlayFirstTrack()
    {
        EnsureQueuePopulated();
        TrackRecord? first = _queue.GoToFirst();
        if (first is not null)
        {
            StartPlaybackForRecord(first);
        }
    }

    public void PlayLastTrack()
    {
        EnsureQueuePopulated();
        TrackRecord? last = _queue.GoToLast();
        if (last is not null)
        {
            StartPlaybackForRecord(last);
        }
    }

    private void HandleTogglePlayPause()
    {
        if (CurrentPlayingTrack is null)
        {
            if (SelectedTrack is not null)
            {
                PlayTrackFromUserSelection(SelectedTrack);
            }
            else if (Tracks.Count > 0)
            {
                PlayFirstTrack();
            }
            return;
        }

        _playback.TogglePlayPause();
    }

    private void PlayTrackFromUserSelection(TrackViewModel? trackVm)
    {
        if (trackVm is null)
        {
            return;
        }

        _queue.SetQueue(Tracks.Select(static t => t.Record), trackVm.Record);
        _queue.SelectTrack(trackVm.Record);
        StartPlaybackForRecord(trackVm.Record);
    }

    private void StartPlaybackForRecord(TrackRecord record)
    {
        if (!_trackLookup.TryGetValue(record.FilePath, out TrackViewModel? vm))
        {
            vm = new TrackViewModel(record, _artworkCache);
        }

        CurrentPlayingTrack = vm;
        SelectedTrack = vm;
        PlaybackPositionMs = 0;
        PlaybackDurationMs = Math.Max(1, record.DurationMs);

        _playback.PlayTrack(record);

        string thumbPath = _artworkCache.GetCacheFilePath(record.FilePath);
        _ = _smtc.UpdateTrackMetadataAsync(record, thumbPath);
    }

    private void EnsureQueuePopulated()
    {
        if (_queue.Count == 0 && Tracks.Count > 0)
        {
            _queue.SetQueue(Tracks.Select(static t => t.Record), CurrentPlayingTrack?.Record);
        }
    }

    private void ToggleShuffle()
    {
        bool next = !IsShuffleEnabled;
        _queue.SetShuffle(next);
        IsShuffleEnabled = next;
        PersistPlaybackPreferences();
    }

    private void CycleRepeatMode()
    {
        RepeatMode = _queue.CycleRepeatMode();
        PersistPlaybackPreferences();
    }

    private void ApplyEqualizerPreset(string presetName)
    {
        _equalizer.ApplyPreset(presetName);
        SyncEqualizerViewFromService();
    }

    private void OnEqualizerBandSliderChanged(int bandIndex, double gainDb)
    {
        _equalizer.SetBandGain(bandIndex, gainDb);
        _suppressPresetApply = true;
        try
        {
            SelectedEqualizerPreset = _equalizer.SelectedPreset;
        }
        finally
        {
            _suppressPresetApply = false;
        }
    }

    private void SyncEqualizerViewFromService()
    {
        IReadOnlyList<double> gains = _equalizer.GetBandGains();
        for (int i = 0; i < EqualizerBands.Count && i < gains.Count; i++)
        {
            EqualizerBands[i].SetGainSilently(gains[i]);
        }

        _suppressPresetApply = true;
        try
        {
            SelectedEqualizerPreset = _equalizer.SelectedPreset;
            IsEqualizerEnabled = _equalizer.IsEnabled;
        }
        finally
        {
            _suppressPresetApply = false;
        }
    }

    private void PersistPlaybackPreferences()
    {
        RagaSettings current = _settingsService.Load();
        current.Volume = Volume;
        current.IsShuffleEnabled = IsShuffleEnabled;
        current.RepeatMode = RepeatMode;
        _settingsService.Save(current);
    }

    private void PersistSortOption()
    {
        RagaSettings current = _settingsService.Load();
        current.SortOption = SelectedSortOption;
        _settingsService.Save(current);
    }

    private async Task SwitchSectionAsync(LibrarySection section)
    {
        ActiveSection = section;
        if (section == LibrarySection.Folders)
        {
            await ReloadWatchedFoldersAsync();
        }
        else if (section == LibrarySection.Library)
        {
            await ReloadTracksAsync();
        }
    }

    private async Task AddFolderAsync()
    {
        try
        {
            WatchedFolder? added = await _folderManager.AddFolderInteractiveAsync();
            if (added is not null)
            {
                await ReloadWatchedFoldersAsync();
                StatusMessage = $"Added folder: {added.FolderPath}";
                await StartScanAsync();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not add folder: {ex.Message}";
        }
    }

    private async Task RemoveFolderAsync(WatchedFolder? folder)
    {
        if (folder is null)
        {
            return;
        }

        try
        {
            bool removed = await _folderManager.RemoveFolderAsync(folder.Id);
            if (removed)
            {
                await ReloadWatchedFoldersAsync();
                StatusMessage = $"Removed folder: {folder.FolderPath}";
                await StartScanAsync();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not remove folder: {ex.Message}";
        }
    }

    private async Task StartScanAsync()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        CancellationToken token = _scanCts.Token;

        try
        {
            IsScanning = true;
            await _indexer.ScanLibraryAsync(cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Library scan cancelled.";
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("LibraryIndexer", ex);
            StatusMessage = $"Scan error: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    private async Task ReloadWatchedFoldersAsync()
    {
        IReadOnlyList<WatchedFolder> folders = await _folderManager.GetWatchedFoldersAsync();
        WatchedFolders.Clear();
        foreach (WatchedFolder folder in folders)
        {
            WatchedFolders.Add(folder);
        }
    }

    private async Task ReloadTracksAsync()
    {
        bool favoritesOnly = SelectedSortOption == TrackSortOption.FavoritesOnly;
        IReadOnlyList<TrackRecord> rows = await _database.QueryTracksAsync(
            SearchQuery,
            favoritesOnly,
            SelectedSortOption);

        var items = new List<TrackViewModel>(rows.Count);
        var lookup = new Dictionary<string, TrackViewModel>(rows.Count, StringComparer.OrdinalIgnoreCase);
        var alphaIndex = new Dictionary<string, int>(27, StringComparer.Ordinal);

        for (int i = 0; i < rows.Count; i++)
        {
            TrackRecord row = rows[i];
            TrackViewModel vm = CurrentPlayingTrack is not null &&
                string.Equals(CurrentPlayingTrack.FilePath, row.FilePath, StringComparison.OrdinalIgnoreCase)
                ? CurrentPlayingTrack
                : new TrackViewModel(row, _artworkCache);

            vm.IsFavorite = row.IsFavorite;
            items.Add(vm);
            lookup[row.FilePath] = vm;

            string sortField = SelectedSortOption switch
            {
                TrackSortOption.Artist => vm.Artist,
                TrackSortOption.Album => vm.Album,
                _ => vm.Title
            };

            string bucket = GetAlphabetBucket(sortField);
            alphaIndex.TryAdd(bucket, i);
        }

        _trackLookup = lookup;
        _alphabetFirstIndex = alphaIndex;
        Tracks.ReplaceAll(items);
        TrackCount = Tracks.Count;
        _queue.SetQueue(rows, CurrentPlayingTrack?.Record);

        NextTrackCommand.RaiseCanExecuteChanged();
        PreviousTrackCommand.RaiseCanExecuteChanged();
        FirstTrackCommand.RaiseCanExecuteChanged();
        LastTrackCommand.RaiseCanExecuteChanged();
    }

    private static string GetAlphabetBucket(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "#";
        }

        char first = char.ToUpperInvariant(text.TrimStart()[0]);
        return first is >= 'A' and <= 'Z' ? first.ToString() : "#";
    }

    private async Task ToggleFavoriteAsync(TrackViewModel? trackVm)
    {
        if (trackVm is null)
        {
            return;
        }

        bool newValue = !trackVm.IsFavorite;
        await _database.SetTrackFavoriteAsync(trackVm.Id, newValue);
        trackVm.IsFavorite = newValue;

        if (_trackLookup.TryGetValue(trackVm.FilePath, out TrackViewModel? listedVm) &&
            !ReferenceEquals(listedVm, trackVm))
        {
            listedVm.IsFavorite = newValue;
        }

        if (CurrentPlayingTrack is not null &&
            string.Equals(CurrentPlayingTrack.FilePath, trackVm.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            CurrentPlayingTrack.IsFavorite = newValue;
            OnPropertyChanged(nameof(IsCurrentTrackFavorite));
        }

        if (SelectedSortOption == TrackSortOption.FavoritesOnly && !newValue)
        {
            await ReloadTracksAsync();
        }
    }

    private void DebounceSearchReload()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && Application.Current is not null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(async () =>
                    {
                        if (!token.IsCancellationRequested && IsLibraryViewVisible)
                        {
                            await ReloadTracksAsync();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Debounced.
            }
        }, token);
    }

    private void OnIndexerProgressChanged(object? sender, IndexProgress e)
    {
        DispatchToUi(() =>
        {
            IsScanning = e.IsScanning;
            if (!string.IsNullOrWhiteSpace(e.StatusMessage))
            {
                StatusMessage = e.StatusMessage;
            }
        });
    }

    private void OnIndexerStageOneCompleted(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            if (IsLibraryViewVisible)
            {
                await ReloadTracksAsync();
            }
        });
    }

    private void OnArtworkCached(object? sender, string filePath)
    {
        DispatchToUi(() =>
        {
            if (_trackLookup.TryGetValue(filePath, out TrackViewModel? vm))
            {
                vm.RefreshThumbnail();
                if (ReferenceEquals(CurrentPlayingTrack, vm))
                {
                    NowPlayingArtwork = vm.Thumbnail;
                    string thumbPath = _artworkCache.GetCacheFilePath(filePath);
                    _ = _smtc.UpdateTrackMetadataAsync(vm.Record, thumbPath);
                }
            }
        });
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs e)
    {
        DispatchToUi(() =>
        {
            IsPlaying = _playback.IsPlaying;
            if (_playback.DurationMs > 0)
            {
                PlaybackDurationMs = _playback.DurationMs;
            }

            _smtc.UpdatePlaybackState(IsPlaying, CurrentPlayingTrack is not null);
            _trayIcon.UpdatePlaybackState(IsPlaying, CurrentPlayingTrack?.Title);
        });
    }

    private void OnPlaybackPositionMsChanged(object? sender, long positionMs)
    {
        if (_isSeeking)
        {
            return;
        }

        DispatchToUi(() =>
        {
            if (_playback.DurationMs > 0)
            {
                PlaybackDurationMs = _playback.DurationMs;
            }

            PlaybackPositionMs = positionMs;
        });
    }

    private static void DispatchToUi(Action action)
    {
        if (Application.Current is null)
        {
            return;
        }

        if (Application.Current.Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            Application.Current.Dispatcher.BeginInvoke(action);
        }
    }

    private static string FormatMilliseconds(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _themeManager.Dispose();
        _playback.Stop();
        _playback.Dispose();
        _smtc.Dispose();
        _trayIcon.Dispose();
    }
}
