using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Raga.Models;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class ThemeAndSortTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;
    private readonly string _dbPath;

    public ThemeAndSortTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaThemeSortTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
        _dbPath = Path.Combine(_tempDir, "raga_library.db");
    }

    [Theory]
    [InlineData(ThemeFamily.Coffee, 5, 59, true, "#18110D")]
    [InlineData(ThemeFamily.Coffee, 6, 0, false, "#FAF4EE")]
    [InlineData(ThemeFamily.Coffee, 17, 59, false, "#FAF4EE")]
    [InlineData(ThemeFamily.Coffee, 18, 0, true, "#18110D")]
    [InlineData(ThemeFamily.AquaticBlueLightGrey, 5, 59, true, "#0E151B")]
    [InlineData(ThemeFamily.AquaticBlueLightGrey, 6, 0, false, "#F2F5F8")]
    [InlineData(ThemeFamily.AquaticBlueLightGrey, 17, 59, false, "#F2F5F8")]
    [InlineData(ThemeFamily.AquaticBlueLightGrey, 18, 0, true, "#0E151B")]
    [InlineData(ThemeFamily.Lavender, 5, 59, true, "#16121E")]
    [InlineData(ThemeFamily.Lavender, 6, 0, false, "#F6F3FA")]
    [InlineData(ThemeFamily.Lavender, 17, 59, false, "#F6F3FA")]
    [InlineData(ThemeFamily.Lavender, 18, 0, true, "#16121E")]
    [InlineData(ThemeFamily.EmeraldSage, 5, 59, true, "#0F1713")]
    [InlineData(ThemeFamily.EmeraldSage, 6, 0, false, "#F1F6F3")]
    [InlineData(ThemeFamily.EmeraldSage, 17, 59, false, "#F1F6F3")]
    [InlineData(ThemeFamily.EmeraldSage, 18, 0, true, "#0F1713")]
    [InlineData(ThemeFamily.CrimsonSlate, 5, 59, true, "#171112")]
    [InlineData(ThemeFamily.CrimsonSlate, 6, 0, false, "#F7F3F3")]
    [InlineData(ThemeFamily.CrimsonSlate, 17, 59, false, "#F7F3F3")]
    [InlineData(ThemeFamily.CrimsonSlate, 18, 0, true, "#171112")]
    public void ThemeManagerService_ResolvesExactPaletteAtScheduleBoundariesAcrossAllFiveFamilies(
        ThemeFamily family,
        int hour,
        int minute,
        bool expectedNight,
        string expectedBackgroundHex)
    {
        DateTime localTime = new(2026, 12, 5, hour, minute, 0, DateTimeKind.Local);
        Assert.Equal(expectedNight, ThemeManagerService.IsNightTime(localTime));

        string isolatedSettings = Path.Combine(_tempDir, $"settings_{family}_{hour}_{minute}.json");
        var settingsService = new AppSettingsService(isolatedSettings);
        RagaSettings seed = settingsService.Load();
        seed.ThemeFamily = family;
        seed.IsManualThemeOverride = false;
        settingsService.Save(seed);

        using var manager = new ThemeManagerService(settingsService, () => localTime);
        Assert.Equal(expectedNight, manager.CurrentIsNight);
        Assert.Equal(expectedBackgroundHex, manager.CurrentPalette.BackgroundHex);
    }

    [Fact]
    public void RagaThemes_ContainsAllFivePairedDayNightPalettesWithExactHexColors()
    {
        Assert.Equal(5, RagaThemes.Pairs.Count);

        ThemePairDefinition coffee = RagaThemes.GetPair(ThemeFamily.Coffee);
        Assert.Equal("#FAF4EE", coffee.Daylight.BackgroundHex);
        Assert.Equal("#EFE4D8", coffee.Daylight.SurfaceHex);
        Assert.Equal("#5C341E", coffee.Daylight.PrimaryHex);
        Assert.Equal("#23150D", coffee.Daylight.TextHex);
        Assert.Equal("#18110D", coffee.Night.BackgroundHex);
        Assert.Equal("#261B14", coffee.Night.SurfaceHex);
        Assert.Equal("#DFB48C", coffee.Night.PrimaryHex);
        Assert.Equal("#F4ECE4", coffee.Night.TextHex);

        ThemePairDefinition aquatic = RagaThemes.GetPair(ThemeFamily.AquaticBlueLightGrey);
        Assert.Equal("#F2F5F8", aquatic.Daylight.BackgroundHex);
        Assert.Equal("#0E151B", aquatic.Night.BackgroundHex);

        ThemePairDefinition lavender = RagaThemes.GetPair(ThemeFamily.Lavender);
        Assert.Equal("#F6F3FA", lavender.Daylight.BackgroundHex);
        Assert.Equal("#16121E", lavender.Night.BackgroundHex);

        ThemePairDefinition emerald = RagaThemes.GetPair(ThemeFamily.EmeraldSage);
        Assert.Equal("#F1F6F3", emerald.Daylight.BackgroundHex);
        Assert.Equal("#0F1713", emerald.Night.BackgroundHex);

        ThemePairDefinition crimson = RagaThemes.GetPair(ThemeFamily.CrimsonSlate);
        Assert.Equal("#F7F3F3", crimson.Daylight.BackgroundHex);
        Assert.Equal("#171112", crimson.Night.BackgroundHex);

        ResourceDictionary dict = ThemeManagerService.BuildThemeResourceDictionary(coffee.Daylight);
        Assert.IsType<SolidColorBrush>(dict["RagaBackgroundBrush"]);
        Assert.IsType<SolidColorBrush>(dict["RagaPrimaryBrush"]);
    }

    [Fact]
    public void ThemeManagerService_HandlesScheduledTransitionsAndManualOverridePersistence()
    {
        DateTime simulatedTime = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Local); // 10:00 AM -> Day
        var settingsService = new AppSettingsService(_settingsPath);
        using var manager = new ThemeManagerService(settingsService, () => simulatedTime);

        Assert.Equal(ThemeFamily.Coffee, manager.CurrentThemeFamily);
        Assert.False(manager.IsManualOverride);
        Assert.False(manager.CurrentIsNight);

        // Advance time to 6:00 PM -> Auto transitions to Night
        simulatedTime = new DateTime(2026, 12, 5, 18, 0, 0, DateTimeKind.Local);
        Assert.True(manager.EvaluateScheduledTransition());
        Assert.True(manager.CurrentIsNight);

        // User toggles Day/Night manually -> switches to Day and remembers manual override
        manager.SetThemeFamily(ThemeFamily.Lavender);
        manager.ToggleDayNightManualOverride();
        Assert.True(manager.IsManualOverride);
        Assert.False(manager.CurrentIsNight);

        // Reload in fresh manager -> persists Lavender + Manual Day override
        using var reloaded = new ThemeManagerService(new AppSettingsService(_settingsPath), () => simulatedTime);
        Assert.Equal(ThemeFamily.Lavender, reloaded.CurrentThemeFamily);
        Assert.True(reloaded.IsManualOverride);
        Assert.False(reloaded.CurrentIsNight);

        // Re-enable Auto schedule at 6:00 PM -> transitions back to Night
        reloaded.SetAutoScheduleEnabled();
        Assert.False(reloaded.IsManualOverride);
        Assert.True(reloaded.CurrentIsNight);
    }

    [Fact]
    public async Task LibraryDatabase_SupportsAllSevenSortOptionsAcross7500Tracks()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        var tracks = new List<TrackRecord>(7500);
        for (int i = 0; i < 7500; i++)
        {
            char letter = (char)('A' + (i % 26));
            tracks.Add(new TrackRecord
            {
                FilePath = $@"C:\Music\{letter}\track_{i:D4}.mp3",
                Title = $"{letter}_Song_{i:D4}",
                Artist = $"{(char)('Z' - (i % 26))}_Artist",
                Album = $"Album_{i % 50:D2}",
                Year = 1990 + (i % 37),
                DurationMs = 200_000,
                IsFavorite = i < 10,
                DateAdded = 1_700_000_000,
                LastModifiedTicks = i
            });
        }

        int upserted = await db.UpsertTracksBatchAsync(tracks, batchSize: 500);
        Assert.Equal(7500, upserted);

        // Mark first 5 tracks as favorites explicitly via SetTrackFavoriteAsync
        IReadOnlyList<TrackRecord> firstPage = await db.QueryTracksAsync(sortOption: TrackSortOption.SongNameAsc);
        Assert.Equal(7500, firstPage.Count);
        Assert.StartsWith("A_", firstPage[0].Title);

        for (int i = 0; i < 5; i++)
        {
            await db.SetTrackFavoriteAsync(firstPage[i].Id, true);
        }

        IReadOnlyList<TrackRecord> desc = await db.QueryTracksAsync(sortOption: TrackSortOption.SongNameDesc);
        Assert.StartsWith("Z_", desc[0].Title);

        IReadOnlyList<TrackRecord> byArtist = await db.QueryTracksAsync(sortOption: TrackSortOption.Artist);
        Assert.StartsWith("A_", byArtist[0].Artist);

        IReadOnlyList<TrackRecord> byAlbum = await db.QueryTracksAsync(sortOption: TrackSortOption.Album);
        Assert.Equal("Album_00", byAlbum[0].Album);

        IReadOnlyList<TrackRecord> newest = await db.QueryTracksAsync(sortOption: TrackSortOption.ReleaseYearNewest);
        Assert.Equal(2026, newest[0].Year);

        IReadOnlyList<TrackRecord> oldest = await db.QueryTracksAsync(sortOption: TrackSortOption.ReleaseYearOldest);
        Assert.Equal(1990, oldest[0].Year);

        IReadOnlyList<TrackRecord> favoritesOnly = await db.QueryTracksAsync(sortOption: TrackSortOption.FavoritesOnly);
        Assert.Equal(5, favoritesOnly.Count);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }
}
