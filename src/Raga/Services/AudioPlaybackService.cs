using System.IO;
using System.Windows.Threading;
using ManagedBass;
using ManagedBass.Aac;
using ManagedBass.Alac;
using ManagedBass.Ape;
using ManagedBass.Flac;
using ManagedBass.Opus;
using ManagedBass.Wma;
using ManagedBass.Wv;
using Raga.Models;

namespace Raga.Services;

public sealed class AudioPlaybackService : IDisposable
{
    private static readonly string[] PluginLibraryNames =
    [
        "bassflac.dll",
        "bass_aac.dll",
        "bassopus.dll",
        "basswma.dll",
        "bassalac.dll",
        "bassape.dll",
        "bass_ape.dll",
        "basswv.dll"
    ];

    private readonly EqualizerService _equalizerService;
    private readonly DispatcherTimer _positionTimer;
    private readonly List<int> _loadedPlugins = [];
    private readonly object _streamLock = new();
    private readonly SyncProcedure _endSyncProc;

    private bool _bassInitialized;
    private int _streamHandle;
    private int _endSyncHandle;
    private TrackRecord? _currentTrack;
    private bool _isPlaying;
    private double _volume = 0.8;
    private long _durationMs;
    private bool _disposed;

    public AudioPlaybackService(EqualizerService equalizerService, double initialVolume = 0.8)
    {
        _equalizerService = equalizerService ?? throw new ArgumentNullException(nameof(equalizerService));
        _volume = Math.Clamp(initialVolume, 0.0, 1.0);
        _endSyncProc = OnBassTrackEnded;

        _positionTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _positionTimer.Tick += OnPositionTimerTick;
    }

    public event EventHandler? PlaybackStateChanged;
    public event EventHandler<long>? PositionMsChanged;
    public event EventHandler? TrackEnded;
    public event EventHandler<string>? PlaybackFailed;

    public TrackRecord? CurrentTrack
    {
        get { lock (_streamLock) return _currentTrack; }
    }

    public bool IsPlaying
    {
        get { lock (_streamLock) return _isPlaying; }
    }

    public long DurationMs
    {
        get
        {
            lock (_streamLock)
            {
                return _durationMs;
            }
        }
    }

    public long PositionMs
    {
        get
        {
            lock (_streamLock)
            {
                if (!_bassInitialized || _streamHandle == 0)
                {
                    return 0;
                }

                long bytePos = Bass.ChannelGetPosition(_streamHandle);
                if (bytePos < 0)
                {
                    return 0;
                }

                double seconds = Bass.ChannelBytes2Seconds(_streamHandle, bytePos);
                if (seconds < 0 || !double.IsFinite(seconds))
                {
                    return 0;
                }

                long ms = (long)Math.Round(seconds * 1000.0);
                return _durationMs > 0 ? Math.Clamp(ms, 0, _durationMs) : Math.Max(0, ms);
            }
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            lock (_streamLock)
            {
                if (_bassInitialized && _streamHandle != 0)
                {
                    Bass.ChannelSetAttribute(_streamHandle, ChannelAttribute.Volume, (float)_volume);
                }
            }
        }
    }

    public bool EnsureInitialized(out string? errorMessage)
    {
        lock (_streamLock)
        {
            if (_bassInitialized)
            {
                errorMessage = null;
                return true;
            }

            try
            {
                bool ok = Bass.Init(-1, 44100, DeviceInitFlags.Default);
                if (!ok && Bass.LastError != Errors.Already)
                {
                    errorMessage = $"Failed to initialize audio device (BASS error: {Bass.LastError}).";
                    return false;
                }

                LoadPluginsLocked();
                _bassInitialized = true;
                errorMessage = null;
                return true;
            }
            catch (DllNotFoundException ex)
            {
                errorMessage = $"Missing native BASS audio DLL: {ex.Message}";
                return false;
            }
            catch (BadImageFormatException ex)
            {
                errorMessage = $"Architecture mismatch loading native BASS DLL (expected x64): {ex.Message}";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"Audio initialization error: {ex.Message}";
                return false;
            }
        }
    }

    public void PlayTrack(TrackRecord track)
    {
        ArgumentNullException.ThrowIfNull(track);

        if (!File.Exists(track.FilePath))
        {
            PlaybackFailed?.Invoke(this, $"Audio file not found: {track.FilePath}");
            return;
        }

        if (!EnsureInitialized(out string? initError))
        {
            PlaybackFailed?.Invoke(this, initError ?? "Audio engine initialization failed.");
            return;
        }

        lock (_streamLock)
        {
            FreeCurrentStreamLocked();

            int newStream = CreateStreamForFile(track.FilePath);
            if (newStream == 0)
            {
                Errors err = Bass.LastError;
                _currentTrack = null;
                _isPlaying = false;
                _durationMs = 0;
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
                PlaybackFailed?.Invoke(this, $"Cannot play \"{track.Title ?? Path.GetFileName(track.FilePath)}\" (BASS error: {err}).");
                return;
            }

            _streamHandle = newStream;
            _currentTrack = track;

            long lengthBytes = Bass.ChannelGetLength(_streamHandle);
            double lengthSeconds = lengthBytes > 0 ? Bass.ChannelBytes2Seconds(_streamHandle, lengthBytes) : 0;
            _durationMs = lengthSeconds > 0 && double.IsFinite(lengthSeconds)
                ? (long)Math.Round(lengthSeconds * 1000.0)
                : Math.Max(0, track.DurationMs);

            Bass.ChannelSetAttribute(_streamHandle, ChannelAttribute.Volume, (float)_volume);
            _equalizerService.AttachToStream(_streamHandle);

            _endSyncHandle = Bass.ChannelSetSync(
                _streamHandle,
                SyncFlags.End | SyncFlags.Onetime,
                0,
                _endSyncProc,
                IntPtr.Zero);

            if (!Bass.ChannelPlay(_streamHandle, Restart: false))
            {
                Errors playErr = Bass.LastError;
                FreeCurrentStreamLocked();
                _currentTrack = null;
                _isPlaying = false;
                _durationMs = 0;
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
                PlaybackFailed?.Invoke(this, $"Playback failed (BASS error: {playErr}).");
                return;
            }

            _isPlaying = true;
            _positionTimer.Start();
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        PositionMsChanged?.Invoke(this, 0);
    }

    public void Pause()
    {
        lock (_streamLock)
        {
            if (!_bassInitialized || _streamHandle == 0 || !_isPlaying)
            {
                return;
            }

            Bass.ChannelPause(_streamHandle);
            _isPlaying = false;
            _positionTimer.Stop();
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        lock (_streamLock)
        {
            if (!_bassInitialized || _streamHandle == 0 || _isPlaying)
            {
                return;
            }

            if (Bass.ChannelPlay(_streamHandle, Restart: false))
            {
                _isPlaying = true;
                _positionTimer.Start();
            }
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void TogglePlayPause()
    {
        if (IsPlaying)
        {
            Pause();
        }
        else
        {
            Resume();
        }
    }

    public long SeekMs(long targetPositionMs)
    {
        long clampedMs;
        lock (_streamLock)
        {
            if (!_bassInitialized || _streamHandle == 0)
            {
                return 0;
            }

            clampedMs = _durationMs > 0
                ? Math.Clamp(targetPositionMs, 0, _durationMs)
                : Math.Max(0, targetPositionMs);

            double seconds = clampedMs / 1000.0;
            long bytePos = Bass.ChannelSeconds2Bytes(_streamHandle, seconds);
            if (bytePos >= 0)
            {
                Bass.ChannelSetPosition(_streamHandle, bytePos);
            }
        }

        PositionMsChanged?.Invoke(this, clampedMs);
        return clampedMs;
    }

    public static long ClampSeekPositionMs(long currentMs, long deltaMs, long durationMs)
    {
        long target = currentMs + deltaMs;
        return durationMs > 0
            ? Math.Clamp(target, 0L, durationMs)
            : Math.Max(0L, target);
    }

    public long SeekRelativeMs(long deltaMs)
    {
        long current = PositionMs;
        long clamped = ClampSeekPositionMs(current, deltaMs, DurationMs);
        return SeekMs(clamped);
    }

    public void Stop()
    {
        lock (_streamLock)
        {
            _positionTimer.Stop();
            FreeCurrentStreamLocked();
            _isPlaying = false;
            _durationMs = 0;
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        PositionMsChanged?.Invoke(this, 0);
    }

    private void LoadPluginsLocked()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (string dllName in PluginLibraryNames)
        {
            string fullPath = Path.Combine(baseDir, dllName);
            string target = File.Exists(fullPath) ? fullPath : dllName;
            int handle = Bass.PluginLoad(target);
            if (handle != 0)
            {
                _loadedPlugins.Add(handle);
            }
        }
    }

    private static int CreateStreamForFile(string filePath)
    {
        const BassFlags flags = BassFlags.Prescan | BassFlags.Float;

        // Primary path: Bass.CreateStream routes through built-in decoders, loaded plugins, and Windows Media Foundation.
        int stream = Bass.CreateStream(filePath, 0, 0, flags);
        if (stream != 0)
        {
            return stream;
        }

        // Retry without BassFlags.Float for codecs/formats preferring native PCM output.
        stream = Bass.CreateStream(filePath, 0, 0, BassFlags.Prescan);
        if (stream != 0)
        {
            return stream;
        }

        // Format-specific ManagedBass add-on fallbacks.
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        try
        {
            return ext switch
            {
                ".flac" => BassFlac.CreateStream(filePath, 0, 0, flags),
                ".aac" => BassAac.CreateStream(filePath, 0, 0, flags),
                ".m4a" or ".3gp" => BassAac.CreateMp4Stream(filePath, 0, 0, flags),
                ".opus" => BassOpus.CreateStream(filePath, 0, 0, flags),
                ".wma" => BassWma.CreateStream(filePath, 0, 0, flags),
                ".alac" => BassAlac.CreateStream(filePath, 0, 0, flags),
                ".ape" => BassApe.CreateStream(filePath, 0, 0, flags),
                ".wv" => BassWv.CreateStream(filePath, 0, 0, flags),
                _ => 0
            };
        }
        catch (DllNotFoundException)
        {
            return 0;
        }
        catch (EntryPointNotFoundException)
        {
            return 0;
        }
    }

    private void FreeCurrentStreamLocked()
    {
        _positionTimer.Stop();
        _equalizerService.DetachFromStream();

        if (_streamHandle != 0)
        {
            if (_endSyncHandle != 0)
            {
                Bass.ChannelRemoveSync(_streamHandle, _endSyncHandle);
                _endSyncHandle = 0;
            }

            Bass.ChannelStop(_streamHandle);
            Bass.StreamFree(_streamHandle);
            _streamHandle = 0;
        }
    }

    private void OnPositionTimerTick(object? sender, EventArgs e)
    {
        if (!_isPlaying)
        {
            return;
        }

        PositionMsChanged?.Invoke(this, PositionMs);
    }

    private void OnBassTrackEnded(int handle, int channel, int data, IntPtr user)
    {
        lock (_streamLock)
        {
            if (handle != _endSyncHandle && channel != _streamHandle)
            {
                return;
            }

            _isPlaying = false;
            _positionTimer.Stop();
        }

        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        TrackEnded?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_streamLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            FreeCurrentStreamLocked();
            _currentTrack = null;
            _isPlaying = false;
            _durationMs = 0;

            if (_bassInitialized)
            {
                foreach (int pluginHandle in _loadedPlugins)
                {
                    Bass.PluginFree(pluginHandle);
                }
                _loadedPlugins.Clear();

                Bass.Free();
                _bassInitialized = false;
            }
        }
    }
}
