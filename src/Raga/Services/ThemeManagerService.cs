using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Raga.Models;

namespace Raga.Services;

public sealed class ThemeManagerService : IDisposable
{
    private readonly AppSettingsService _settingsService;
    private readonly Func<DateTime> _localTimeProvider;
    private DispatcherTimer? _scheduleTimer;
    private ResourceDictionary? _activeThemeDictionary;

    private ThemeFamily _themeFamily;
    private bool _isManualOverride;
    private bool _manualIsNightMode;
    private bool _currentIsNight;
    private bool _disposed;

    public ThemeManagerService(
        AppSettingsService settingsService,
        Func<DateTime>? localTimeProvider = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _localTimeProvider = localTimeProvider ?? (static () => DateTime.Now);

        RagaSettings saved = _settingsService.Load();
        _themeFamily = saved.ThemeFamily;
        _isManualOverride = saved.IsManualThemeOverride;
        _manualIsNightMode = saved.ManualIsNightMode;
        _currentIsNight = ResolveIsNightMode();
    }

    public event EventHandler? ThemeChanged;

    public ThemeFamily CurrentThemeFamily => _themeFamily;
    public bool IsManualOverride => _isManualOverride;
    public bool CurrentIsNight => _currentIsNight;

    public ThemeVariantPalette CurrentPalette
    {
        get
        {
            ThemePairDefinition pair = RagaThemes.GetPair(_themeFamily);
            return _currentIsNight ? pair.Night : pair.Daylight;
        }
    }

    public static bool IsNightTime(DateTime localTime)
    {
        // Daylight: 06:00 AM - 05:59 PM (hours 6..17); Night: 06:00 PM - 05:59 AM (hours 18..23, 0..5).
        int hour = localTime.Hour;
        return hour < 6 || hour >= 18;
    }

    public void StartSchedulerAndApply()
    {
        ApplyCurrentTheme(force: true);

        if (_scheduleTimer is null && Application.Current is not null)
        {
            _scheduleTimer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _scheduleTimer.Tick += (_, _) => EvaluateScheduledTransition();
            _scheduleTimer.Start();

            SystemEvents.TimeChanged += OnSystemTimeChanged;
        }
    }

    public void SetThemeFamily(ThemeFamily family)
    {
        if (_themeFamily == family)
        {
            return;
        }

        _themeFamily = family;
        PersistThemeSettings();
        ApplyCurrentTheme(force: true);
    }

    public void ToggleDayNightManualOverride()
    {
        _isManualOverride = true;
        _manualIsNightMode = !_currentIsNight;
        PersistThemeSettings();
        ApplyCurrentTheme(force: true);
    }

    public void SetAutoScheduleEnabled()
    {
        if (!_isManualOverride)
        {
            return;
        }

        _isManualOverride = false;
        PersistThemeSettings();
        ApplyCurrentTheme(force: true);
    }

    public bool EvaluateScheduledTransition()
    {
        if (_isManualOverride)
        {
            return false;
        }

        bool targetIsNight = ResolveIsNightMode();
        if (targetIsNight == _currentIsNight)
        {
            return false;
        }

        ApplyCurrentTheme(force: true);
        return true;
    }

    private bool ResolveIsNightMode()
    {
        return _isManualOverride
            ? _manualIsNightMode
            : IsNightTime(_localTimeProvider());
    }

    private void ApplyCurrentTheme(bool force)
    {
        bool targetIsNight = ResolveIsNightMode();
        if (!force && targetIsNight == _currentIsNight)
        {
            return;
        }

        _currentIsNight = targetIsNight;
        ThemeVariantPalette palette = CurrentPalette;

        if (Application.Current is not null)
        {
            ResourceDictionary newDict = BuildThemeResourceDictionary(palette);

            if (_activeThemeDictionary is not null)
            {
                Application.Current.Resources.MergedDictionaries.Remove(_activeThemeDictionary);
            }

            Application.Current.Resources.MergedDictionaries.Add(newDict);
            _activeThemeDictionary = newDict;

            try
            {
#pragma warning disable WPF0001
                Application.Current.ThemeMode = targetIsNight ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
            }
            catch
            {
                // Ignore if running in headless test context without full WPF theme host.
            }
        }

        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public static ResourceDictionary BuildThemeResourceDictionary(ThemeVariantPalette palette)
    {
        Color bg = ParseColor(palette.BackgroundHex);
        Color surface = ParseColor(palette.SurfaceHex);
        Color primary = ParseColor(palette.PrimaryHex);
        Color text = ParseColor(palette.TextHex);

        Color secondaryText = Color.FromArgb(184, text.R, text.G, text.B);
        Color mutedText = Color.FromArgb(128, text.R, text.G, text.B);
        Color border = Color.FromArgb(38, text.R, text.G, text.B);
        Color hover = Color.FromArgb(34, primary.R, primary.G, primary.B);
        Color primarySubtle = Color.FromArgb(48, primary.R, primary.G, primary.B);

        double primaryLuminance = (0.299 * primary.R + 0.587 * primary.G + 0.114 * primary.B) / 255.0;
        Color primaryForeground = primaryLuminance > 0.58
            ? Color.FromRgb(20, 20, 20)
            : Color.FromRgb(255, 255, 255);

        var dict = new ResourceDictionary
        {
            ["RagaBackgroundColor"] = bg,
            ["RagaSurfaceColor"] = surface,
            ["RagaPrimaryColor"] = primary,
            ["RagaTextColor"] = text,

            ["RagaBackgroundBrush"] = CreateFrozenBrush(bg),
            ["RagaSurfaceBrush"] = CreateFrozenBrush(surface),
            ["RagaPrimaryBrush"] = CreateFrozenBrush(primary),
            ["RagaTextBrush"] = CreateFrozenBrush(text),
            ["RagaSecondaryTextBrush"] = CreateFrozenBrush(secondaryText),
            ["RagaMutedTextBrush"] = CreateFrozenBrush(mutedText),
            ["RagaBorderBrush"] = CreateFrozenBrush(border),
            ["RagaHoverBrush"] = CreateFrozenBrush(hover),
            ["RagaPrimarySubtleBrush"] = CreateFrozenBrush(primarySubtle),
            ["RagaPrimaryForegroundBrush"] = CreateFrozenBrush(primaryForeground)
        };

        return dict;
    }

    private static Color ParseColor(string hex)
        => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => EvaluateScheduledTransition());
    }

    private void PersistThemeSettings()
    {
        RagaSettings current = _settingsService.Load();
        current.ThemeFamily = _themeFamily;
        current.IsManualThemeOverride = _isManualOverride;
        current.ManualIsNightMode = _manualIsNightMode;
        _settingsService.Save(current);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_scheduleTimer is not null)
        {
            _scheduleTimer.Stop();
            _scheduleTimer = null;
        }

        try
        {
            SystemEvents.TimeChanged -= OnSystemTimeChanged;
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}
