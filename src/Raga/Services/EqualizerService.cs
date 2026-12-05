using ManagedBass;
using ManagedBass.Fx;
using Raga.Models;

namespace Raga.Services;

public sealed class EqualizerService
{
    private readonly AppSettingsService _settingsService;
    private readonly double[] _gains = new double[EqualizerPresets.BandFrequenciesHz.Length];
    private readonly object _lock = new();

    private bool _isEnabled;
    private string _selectedPreset;
    private int _activeStreamHandle;
    private int _eqFxHandle;
    private int _maxActiveBandIndex = -1;

    public EqualizerService(AppSettingsService settingsService)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        RagaSettings saved = _settingsService.Load();
        _isEnabled = saved.IsEqualizerEnabled;
        _selectedPreset = saved.EqualizerPreset;
        Array.Copy(saved.EqualizerBands, _gains, _gains.Length);
    }

    public event EventHandler? EqualizerChanged;

    public bool IsEnabled
    {
        get
        {
            lock (_lock) return _isEnabled;
        }
    }

    public string SelectedPreset
    {
        get
        {
            lock (_lock) return _selectedPreset;
        }
    }

    public IReadOnlyList<double> GetBandGains()
    {
        lock (_lock) return _gains.ToArray();
    }

    public void SetEnabled(bool enabled)
    {
        lock (_lock)
        {
            if (_isEnabled == enabled)
            {
                return;
            }

            _isEnabled = enabled;
            ReapplyToActiveStreamLocked();
            PersistLocked();
        }

        EqualizerChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyPreset(string presetName)
    {
        EqualizerPresetDefinition? preset = EqualizerPresets.FindByName(presetName);
        if (preset is null)
        {
            return;
        }

        lock (_lock)
        {
            _selectedPreset = preset.Name;
            Array.Copy(preset.Gains, _gains, _gains.Length);
            ReapplyToActiveStreamLocked();
            PersistLocked();
        }

        EqualizerChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetBandGain(int bandIndex, double gainDb)
    {
        if (bandIndex < 0 || bandIndex >= _gains.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(bandIndex));
        }

        double clamped = Math.Clamp(gainDb, EqualizerPresets.MinGainDb, EqualizerPresets.MaxGainDb);

        lock (_lock)
        {
            _gains[bandIndex] = clamped;
            _selectedPreset = MatchPresetOrCustomLocked();

            if (_isEnabled && _activeStreamHandle != 0 && _eqFxHandle != 0 && bandIndex <= _maxActiveBandIndex)
            {
                ApplyBandParameterLocked(bandIndex, _gains[bandIndex]);
            }

            PersistLocked();
        }

        EqualizerChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AttachToStream(int streamHandle)
    {
        lock (_lock)
        {
            DetachFromActiveStreamLocked();
            _activeStreamHandle = streamHandle;

            if (_activeStreamHandle != 0 && _isEnabled)
            {
                AttachEffectLocked();
            }
        }
    }

    public void DetachFromStream()
    {
        lock (_lock)
        {
            DetachFromActiveStreamLocked();
            _activeStreamHandle = 0;
        }
    }

    private void ReapplyToActiveStreamLocked()
    {
        if (_activeStreamHandle == 0)
        {
            return;
        }

        DetachFromActiveStreamLocked();
        if (_isEnabled)
        {
            AttachEffectLocked();
        }
    }

    private void AttachEffectLocked()
    {
        if (_activeStreamHandle == 0)
        {
            return;
        }

        try
        {
            // Ensure bass_fx native DLL is loaded and usable before calling ChannelSetFX.
            _ = BassFx.Version;

            int handle = Bass.ChannelSetFX(_activeStreamHandle, EffectType.PeakEQ, 0);
            if (handle == 0)
            {
                return;
            }

            _eqFxHandle = handle;

            double maxCenterHz = 20000.0;
            if (Bass.ChannelGetInfo(_activeStreamHandle, out ChannelInfo info) && info.Frequency > 0)
            {
                maxCenterHz = info.Frequency * 0.48;
            }

            _maxActiveBandIndex = -1;
            for (int i = 0; i < EqualizerPresets.BandFrequenciesHz.Length; i++)
            {
                float freq = EqualizerPresets.BandFrequenciesHz[i];
                if (freq > maxCenterHz)
                {
                    break;
                }

                _maxActiveBandIndex = i;
                ApplyBandParameterLocked(i, _gains[i]);
            }
        }
        catch (DllNotFoundException)
        {
            _eqFxHandle = 0;
            _maxActiveBandIndex = -1;
        }
        catch (EntryPointNotFoundException)
        {
            _eqFxHandle = 0;
            _maxActiveBandIndex = -1;
        }
    }

    private void ApplyBandParameterLocked(int bandIndex, double gainDb)
    {
        if (_eqFxHandle == 0)
        {
            return;
        }

        var parameters = new PeakEQParameters
        {
            lBand = bandIndex,
            fCenter = EqualizerPresets.BandFrequenciesHz[bandIndex],
            fBandwidth = 1.0f,
            fQ = 0.0f,
            fGain = (float)gainDb,
            lChannel = FXChannelFlags.All
        };

        Bass.FXSetParameters(_eqFxHandle, parameters);
    }

    private void DetachFromActiveStreamLocked()
    {
        if (_activeStreamHandle != 0 && _eqFxHandle != 0)
        {
            try
            {
                Bass.ChannelRemoveFX(_activeStreamHandle, _eqFxHandle);
            }
            catch
            {
                // Stream may already be freed.
            }
        }

        _eqFxHandle = 0;
        _maxActiveBandIndex = -1;
    }

    private string MatchPresetOrCustomLocked()
    {
        foreach (EqualizerPresetDefinition preset in EqualizerPresets.BuiltInPresets)
        {
            bool matches = true;
            for (int i = 0; i < _gains.Length; i++)
            {
                if (Math.Abs(_gains[i] - preset.Gains[i]) > 0.05)
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return preset.Name;
            }
        }

        return EqualizerPresets.CustomPresetName;
    }

    private void PersistLocked()
    {
        RagaSettings current = _settingsService.Load();
        current.IsEqualizerEnabled = _isEnabled;
        current.EqualizerPreset = _selectedPreset;
        current.EqualizerBands = _gains.ToArray();
        _settingsService.Save(current);
    }
}
