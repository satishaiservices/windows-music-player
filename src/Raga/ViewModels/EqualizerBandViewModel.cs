using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Raga.ViewModels;

public sealed class EqualizerBandViewModel : INotifyPropertyChanged
{
    private readonly Action<int, double> _onGainChanged;
    private double _gainDb;
    private bool _suppressNotification;

    public EqualizerBandViewModel(int index, string frequencyLabel, double initialGainDb, Action<int, double> onGainChanged)
    {
        Index = index;
        FrequencyLabel = frequencyLabel;
        _gainDb = initialGainDb;
        _onGainChanged = onGainChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }
    public string FrequencyLabel { get; }

    public double GainDb
    {
        get => _gainDb;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 1), -12.0, 12.0);
            if (Math.Abs(_gainDb - clamped) > 0.01)
            {
                _gainDb = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(GainDisplay));
                if (!_suppressNotification)
                {
                    _onGainChanged(Index, clamped);
                }
            }
        }
    }

    public string GainDisplay => _gainDb >= 0
        ? $"+{_gainDb:0.0} dB"
        : $"{_gainDb:0.0} dB";

    public void SetGainSilently(double gainDb)
    {
        _suppressNotification = true;
        try
        {
            GainDb = gainDb;
        }
        finally
        {
            _suppressNotification = false;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
