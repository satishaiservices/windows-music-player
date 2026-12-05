using Raga.Models;

namespace Raga.Services;

public sealed class PlaybackQueueService
{
    private readonly List<TrackRecord> _baseQueue = [];
    private readonly List<TrackRecord> _activeQueue = [];
    private readonly Random _random;

    private int _currentIndex = -1;
    private bool _isShuffleEnabled;
    private RepeatMode _repeatMode = RepeatMode.Off;

    public PlaybackQueueService(Random? random = null)
    {
        _random = random ?? Random.Shared;
    }

    public IReadOnlyList<TrackRecord> ActiveQueue => _activeQueue;
    public int CurrentIndex => _currentIndex;
    public int Count => _activeQueue.Count;
    public bool IsShuffleEnabled => _isShuffleEnabled;
    public RepeatMode RepeatMode => _repeatMode;

    public TrackRecord? CurrentTrack =>
        _currentIndex >= 0 && _currentIndex < _activeQueue.Count
            ? _activeQueue[_currentIndex]
            : null;

    public void SetQueue(IEnumerable<TrackRecord> tracks, TrackRecord? activeTrack = null)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        TrackRecord? preservedTrack = activeTrack ?? CurrentTrack;

        _baseQueue.Clear();
        _baseQueue.AddRange(tracks);

        RebuildActiveQueue(preservedTrack);
    }

    public void SetShuffle(bool enabled)
    {
        if (_isShuffleEnabled == enabled)
        {
            return;
        }

        TrackRecord? current = CurrentTrack;
        _isShuffleEnabled = enabled;
        RebuildActiveQueue(current);
    }

    public RepeatMode CycleRepeatMode()
    {
        _repeatMode = _repeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        return _repeatMode;
    }

    public void SetRepeatMode(RepeatMode mode)
    {
        _repeatMode = Enum.IsDefined(mode) ? mode : RepeatMode.Off;
    }

    public TrackRecord? SelectTrack(TrackRecord track)
    {
        ArgumentNullException.ThrowIfNull(track);
        int idx = FindTrackIndex(_activeQueue, track);
        if (idx < 0)
        {
            return null;
        }

        _currentIndex = idx;
        return _activeQueue[_currentIndex];
    }

    public TrackRecord? MoveNext(bool isAutoAdvance = false)
    {
        if (_activeQueue.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        if (isAutoAdvance && _repeatMode == RepeatMode.One && _currentIndex >= 0 && _currentIndex < _activeQueue.Count)
        {
            return _activeQueue[_currentIndex];
        }

        if (_currentIndex + 1 < _activeQueue.Count)
        {
            _currentIndex++;
            return _activeQueue[_currentIndex];
        }

        if (_repeatMode == RepeatMode.All || !isAutoAdvance)
        {
            _currentIndex = 0;
            return _activeQueue[0];
        }

        return null;
    }

    public TrackRecord? MovePrevious()
    {
        if (_activeQueue.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        if (_currentIndex > 0)
        {
            _currentIndex--;
            return _activeQueue[_currentIndex];
        }

        if (_repeatMode == RepeatMode.All)
        {
            _currentIndex = _activeQueue.Count - 1;
            return _activeQueue[_currentIndex];
        }

        _currentIndex = 0;
        return _activeQueue[0];
    }

    public TrackRecord? GoToFirst()
    {
        if (_activeQueue.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        _currentIndex = 0;
        return _activeQueue[0];
    }

    public TrackRecord? GoToLast()
    {
        if (_activeQueue.Count == 0)
        {
            _currentIndex = -1;
            return null;
        }

        _currentIndex = _activeQueue.Count - 1;
        return _activeQueue[_currentIndex];
    }

    private void RebuildActiveQueue(TrackRecord? preservedTrack)
    {
        _activeQueue.Clear();
        if (_baseQueue.Count == 0)
        {
            _currentIndex = -1;
            return;
        }

        _activeQueue.AddRange(_baseQueue);

        if (_isShuffleEnabled)
        {
            // Fisher-Yates shuffle across the queue.
            for (int i = _activeQueue.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                (_activeQueue[i], _activeQueue[j]) = (_activeQueue[j], _activeQueue[i]);
            }

            // Keep the currently playing track pinned to index 0 when toggling shuffle on.
            if (preservedTrack is not null)
            {
                int found = FindTrackIndex(_activeQueue, preservedTrack);
                if (found > 0)
                {
                    (_activeQueue[0], _activeQueue[found]) = (_activeQueue[found], _activeQueue[0]);
                }
            }
        }

        if (preservedTrack is not null)
        {
            int idx = FindTrackIndex(_activeQueue, preservedTrack);
            _currentIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            _currentIndex = -1;
        }
    }

    private static int FindTrackIndex(List<TrackRecord> list, TrackRecord target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id > 0 && target.Id > 0 && list[i].Id == target.Id)
            {
                return i;
            }

            if (string.Equals(list[i].FilePath, target.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
