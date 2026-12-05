using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Raga.Models;

namespace Raga.Services;

public sealed class RagaSettings
{
    public bool IsEqualizerEnabled { get; set; } = true;
    public string EqualizerPreset { get; set; } = "Flat";
    public double[] EqualizerBands { get; set; } = new double[10];
    public double Volume { get; set; } = 0.8;
    public bool IsShuffleEnabled { get; set; }
    public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
    public TrackSortOption SortOption { get; set; } = TrackSortOption.SongNameAsc;
    public ThemeFamily ThemeFamily { get; set; } = ThemeFamily.Coffee;
    public bool IsManualThemeOverride { get; set; }
    public bool ManualIsNightMode { get; set; }
}

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;
    private readonly object _syncLock = new();

    public AppSettingsService(string? settingsFilePath = null)
    {
        _settingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? AppPaths.SettingsFilePath
            : Path.GetFullPath(settingsFilePath);
    }

    public string SettingsFilePath => _settingsFilePath;

    public RagaSettings Load()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_settingsFilePath))
                {
                    return Sanitize(new RagaSettings());
                }

                string json = File.ReadAllText(_settingsFilePath);
                RagaSettings? loaded = JsonSerializer.Deserialize<RagaSettings>(json, JsonOptions);
                return Sanitize(loaded ?? new RagaSettings());
            }
            catch
            {
                return Sanitize(new RagaSettings());
            }
        }
    }

    public void Save(RagaSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RagaSettings sanitized = Sanitize(settings);

        lock (_syncLock)
        {
            string? directory = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(sanitized, JsonOptions);
            string tempPath = $"{_settingsFilePath}.{Environment.CurrentManagedThreadId}.tmp";

            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _settingsFilePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore */ }
                }
            }
        }
    }

    private static RagaSettings Sanitize(RagaSettings source)
    {
        double[] bands = new double[EqualizerPresets.BandFrequenciesHz.Length];
        if (source.EqualizerBands is not null)
        {
            int copyCount = Math.Min(bands.Length, source.EqualizerBands.Length);
            for (int i = 0; i < copyCount; i++)
            {
                double val = source.EqualizerBands[i];
                bands[i] = double.IsFinite(val)
                    ? Math.Clamp(val, EqualizerPresets.MinGainDb, EqualizerPresets.MaxGainDb)
                    : 0.0;
            }
        }

        string preset = string.IsNullOrWhiteSpace(source.EqualizerPreset)
            ? "Flat"
            : source.EqualizerPreset.Trim();

        double volume = double.IsFinite(source.Volume)
            ? Math.Clamp(source.Volume, 0.0, 1.0)
            : 0.8;

        RepeatMode repeat = Enum.IsDefined(source.RepeatMode) ? source.RepeatMode : RepeatMode.Off;
        TrackSortOption sort = Enum.IsDefined(source.SortOption) ? source.SortOption : TrackSortOption.SongNameAsc;
        ThemeFamily themeFamily = Enum.IsDefined(source.ThemeFamily) ? source.ThemeFamily : ThemeFamily.Coffee;

        return new RagaSettings
        {
            IsEqualizerEnabled = source.IsEqualizerEnabled,
            EqualizerPreset = preset,
            EqualizerBands = bands,
            Volume = volume,
            IsShuffleEnabled = source.IsShuffleEnabled,
            RepeatMode = repeat,
            SortOption = sort,
            ThemeFamily = themeFamily,
            IsManualThemeOverride = source.IsManualThemeOverride,
            ManualIsNightMode = source.ManualIsNightMode
        };
    }
}
