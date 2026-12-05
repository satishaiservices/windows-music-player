using System.IO;
using Raga.Models;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class PlaybackQueueAndEqualizerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;

    public PlaybackQueueAndEqualizerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaQueueEqTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void PlaybackQueueService_SupportsFirstLastShuffleSyncAndRepeatModes()
    {
        var tracks = Enumerable.Range(1, 5)
            .Select(i => new TrackRecord
            {
                Id = i,
                FilePath = $@"C:\Music\track_{i}.mp3",
                Title = $"Track {i}"
            })
            .ToList();

        var queue = new PlaybackQueueService(new Random(42));
        queue.SetQueue(tracks);

        // Go to First and Last
        TrackRecord? first = queue.GoToFirst();
        Assert.NotNull(first);
        Assert.Equal(0, queue.CurrentIndex);
        Assert.Equal(1, first.Id);

        TrackRecord? last = queue.GoToLast();
        Assert.NotNull(last);
        Assert.Equal(4, queue.CurrentIndex);
        Assert.Equal(5, last.Id);

        // Toggle Shuffle ON while Track 3 is selected -> Track 3 stays current at index 0
        queue.SelectTrack(tracks[2]);
        queue.SetShuffle(true);
        Assert.True(queue.IsShuffleEnabled);
        Assert.Equal(3, queue.CurrentTrack?.Id);
        Assert.Equal(0, queue.CurrentIndex);
        Assert.Equal(5, queue.Count);

        // Toggle Shuffle OFF -> restores original order and syncs CurrentIndex back to 2
        queue.SetShuffle(false);
        Assert.False(queue.IsShuffleEnabled);
        Assert.Equal(3, queue.CurrentTrack?.Id);
        Assert.Equal(2, queue.CurrentIndex);

        // Repeat cycling: Off -> All -> One -> Off
        Assert.Equal(RepeatMode.Off, queue.RepeatMode);
        Assert.Equal(RepeatMode.All, queue.CycleRepeatMode());
        Assert.Equal(RepeatMode.One, queue.CycleRepeatMode());
        Assert.Equal(RepeatMode.Off, queue.CycleRepeatMode());

        // Auto-advance with Repeat One stays on same track
        queue.SetRepeatMode(RepeatMode.One);
        TrackRecord? repeated = queue.MoveNext(isAutoAdvance: true);
        Assert.Equal(3, repeated?.Id);

        // Auto-advance with Repeat All wraps from last to first
        queue.SetRepeatMode(RepeatMode.All);
        queue.GoToLast();
        TrackRecord? wrapped = queue.MoveNext(isAutoAdvance: true);
        Assert.Equal(1, wrapped?.Id);

        // Auto-advance with Repeat Off stops at end
        queue.SetRepeatMode(RepeatMode.Off);
        queue.GoToLast();
        Assert.Null(queue.MoveNext(isAutoAdvance: true));
    }

    [Fact]
    public void EqualizerService_PersistsPresetsCustomBandsAndBypassState()
    {
        var settingsService = new AppSettingsService(_settingsPath);
        var eq = new EqualizerService(settingsService);

        string[] expectedPresets =
        [
            "Flat", "Rock", "Pop", "Jazz", "Classical",
            "Bass Boost", "Treble Boost", "Vocal", "Electronic", "Acoustic"
        ];

        foreach (string preset in expectedPresets)
        {
            Assert.NotNull(EqualizerPresets.FindByName(preset));
        }

        eq.ApplyPreset("Rock");
        eq.SetBandGain(0, 15.0); // Clamped to +12 dB
        eq.SetBandGain(9, -18.0); // Clamped to -12 dB
        eq.SetEnabled(false);

        // Reload from settings.json in a fresh service instance
        var reloadedEq = new EqualizerService(new AppSettingsService(_settingsPath));
        Assert.False(reloadedEq.IsEnabled);
        Assert.Equal(EqualizerPresets.CustomPresetName, reloadedEq.SelectedPreset);
        IReadOnlyList<double> gains = reloadedEq.GetBandGains();
        Assert.Equal(10, gains.Count);
        Assert.Equal(12.0, gains[0]);
        Assert.Equal(-12.0, gains[9]);
    }

    [Theory]
    [InlineData(0, -5000, 180000, 0)]
    [InlineData(2500, -5000, 180000, 0)]
    [InlineData(10000, -5000, 180000, 5000)]
    [InlineData(10000, 5000, 180000, 15000)]
    [InlineData(177500, 5000, 180000, 180000)]
    [InlineData(180000, 5000, 180000, 180000)]
    public void ClampSeekPositionMs_ClampsScrubStepSafelyBetweenZeroAndDuration(
        long currentMs,
        long deltaMs,
        long durationMs,
        long expectedMs)
    {
        long actual = AudioPlaybackService.ClampSeekPositionMs(currentMs, deltaMs, durationMs);
        Assert.Equal(expectedMs, actual);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }
}
