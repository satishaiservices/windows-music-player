using System.IO;
using Raga.Models;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Raga.Services;

public sealed class SmtcService : IDisposable
{
    private MediaPlayer? _winRtMediaPlayer;
    private SystemMediaTransportControls? _smtc;
    private bool _disposed;

    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? StopRequested;

    public void Initialize()
    {
        if (_smtc is not null || _disposed)
        {
            return;
        }

        try
        {
            _winRtMediaPlayer = new MediaPlayer();
            _winRtMediaPlayer.CommandManager.IsEnabled = false;

            _smtc = _winRtMediaPlayer.SystemMediaTransportControls;
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;

            _smtc.ButtonPressed += OnSmtcButtonPressed;
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("SmtcService.Initialize", ex);
            _smtc = null;
        }
    }

    public void UpdatePlaybackState(bool isPlaying, bool hasTrack)
    {
        if (_smtc is null || _disposed)
        {
            return;
        }

        try
        {
            _smtc.PlaybackStatus = !hasTrack
                ? MediaPlaybackStatus.Closed
                : (isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused);
        }
        catch
        {
            // Ignore transient WinRT shell state errors.
        }
    }

    public async Task UpdateTrackMetadataAsync(TrackRecord? track, string? thumbnailFilePath)
    {
        if (_smtc is null || _disposed)
        {
            return;
        }

        try
        {
            SystemMediaTransportControlsDisplayUpdater updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;

            if (track is null)
            {
                updater.ClearAll();
                updater.Update();
                return;
            }

            updater.MusicProperties.Title = string.IsNullOrWhiteSpace(track.Title)
                ? Path.GetFileNameWithoutExtension(track.FilePath)
                : track.Title;
            updater.MusicProperties.Artist = string.IsNullOrWhiteSpace(track.Artist)
                ? "Unknown Artist"
                : track.Artist;
            updater.MusicProperties.AlbumTitle = string.IsNullOrWhiteSpace(track.Album)
                ? "Unknown Album"
                : track.Album;

            if (!string.IsNullOrWhiteSpace(thumbnailFilePath) && File.Exists(thumbnailFilePath))
            {
                try
                {
                    StorageFile thumbFile = await StorageFile.GetFileFromPathAsync(thumbnailFilePath);
                    updater.Thumbnail = RandomAccessStreamReference.CreateFromFile(thumbFile);
                }
                catch
                {
                    updater.Thumbnail = null;
                }
            }
            else
            {
                updater.Thumbnail = null;
            }

            updater.Update();
        }
        catch
        {
            // Ignore non-fatal SMTC metadata update failures.
        }
    }

    private void OnSmtcButtonPressed(
        SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
                PlayRequested?.Invoke(this, EventArgs.Empty);
                break;
            case SystemMediaTransportControlsButton.Pause:
                PauseRequested?.Invoke(this, EventArgs.Empty);
                break;
            case SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke(this, EventArgs.Empty);
                break;
            case SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke(this, EventArgs.Empty);
                break;
            case SystemMediaTransportControlsButton.Stop:
                StopRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_smtc is not null)
        {
            try
            {
                _smtc.ButtonPressed -= OnSmtcButtonPressed;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                _smtc.IsEnabled = false;
            }
            catch
            {
                // Ignore cleanup errors.
            }
            _smtc = null;
        }

        _winRtMediaPlayer?.Dispose();
        _winRtMediaPlayer = null;
    }
}
