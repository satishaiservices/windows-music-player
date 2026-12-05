namespace Raga.Models;

public enum RepeatMode
{
    Off = 0,
    All = 1,
    One = 2
}

public sealed record EqualizerPresetDefinition(string Name, double[] Gains);

public static class EqualizerPresets
{
    public const double MinGainDb = -12.0;
    public const double MaxGainDb = 12.0;
    public const string CustomPresetName = "Custom";

    public static readonly float[] BandFrequenciesHz =
    [
        31f, 62f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f
    ];

    public static readonly string[] BandLabels =
    [
        "31 Hz", "62 Hz", "125 Hz", "250 Hz", "500 Hz",
        "1 kHz", "2 kHz", "4 kHz", "8 kHz", "16 kHz"
    ];

    public static readonly IReadOnlyList<EqualizerPresetDefinition> BuiltInPresets =
    [
        new("Flat",         [ 0.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.0]),
        new("Rock",         [ 5.0,  4.0,  3.0,  1.0, -1.0, -1.0,  1.0,  3.0,  4.0,  5.0]),
        new("Pop",          [-1.0,  2.0,  4.0,  5.0,  3.0,  0.0, -1.0, -1.0,  2.0,  3.0]),
        new("Jazz",         [ 3.0,  2.0,  1.0,  2.0, -2.0, -2.0,  0.0,  2.0,  3.0,  4.0]),
        new("Classical",    [ 4.0,  3.0,  2.0,  1.0, -1.0, -1.0,  0.0,  2.0,  3.0,  4.0]),
        new("Bass Boost",   [ 8.0,  7.0,  5.0,  3.0,  1.0,  0.0,  0.0,  0.0,  0.0,  0.0]),
        new("Treble Boost", [ 0.0,  0.0,  0.0,  0.0,  0.0,  1.0,  3.0,  5.0,  7.0,  8.0]),
        new("Vocal",        [-2.0, -1.0,  0.0,  2.0,  5.0,  5.0,  4.0,  2.0,  0.0, -1.0]),
        new("Electronic",   [ 5.0,  4.0,  1.0,  0.0, -2.0,  1.0,  2.0,  4.0,  5.0,  6.0]),
        new("Acoustic",     [ 3.0,  2.0,  1.0,  1.0,  2.0,  1.0,  2.0,  3.0,  3.0,  2.0])
    ];

    public static EqualizerPresetDefinition? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return BuiltInPresets.FirstOrDefault(p =>
            string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
