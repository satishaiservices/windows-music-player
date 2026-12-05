namespace Raga.Models;

public enum TrackSortOption
{
    SongNameAsc,
    SongNameDesc,
    Artist,
    Album,
    ReleaseYearNewest,
    ReleaseYearOldest,
    FavoritesOnly
}

public static class TrackSortOptions
{
    public static readonly IReadOnlyList<(TrackSortOption Option, string DisplayName)> All =
    [
        (TrackSortOption.SongNameAsc, "Song Name A-Z"),
        (TrackSortOption.SongNameDesc, "Song Name Z-A"),
        (TrackSortOption.Artist, "Artist"),
        (TrackSortOption.Album, "Album"),
        (TrackSortOption.ReleaseYearNewest, "Release Year (Newest)"),
        (TrackSortOption.ReleaseYearOldest, "Release Year (Oldest)"),
        (TrackSortOption.FavoritesOnly, "Favorites Only")
    ];
}

public enum ThemeFamily
{
    Coffee,
    AquaticBlueLightGrey,
    Lavender,
    EmeraldSage,
    CrimsonSlate
}

public sealed record ThemeVariantPalette(
    string DisplayName,
    string BackgroundHex,
    string SurfaceHex,
    string PrimaryHex,
    string TextHex);

public sealed record ThemePairDefinition(
    ThemeFamily Family,
    string DisplayName,
    ThemeVariantPalette Daylight,
    ThemeVariantPalette Night);

public static class RagaThemes
{
    public static readonly IReadOnlyList<ThemePairDefinition> Pairs =
    [
        new(
            ThemeFamily.Coffee,
            "Coffee",
            new ThemeVariantPalette("Daylight Latte", "#FAF4EE", "#EFE4D8", "#5C341E", "#23150D"),
            new ThemeVariantPalette("Night Espresso", "#18110D", "#261B14", "#DFB48C", "#F4ECE4")),

        new(
            ThemeFamily.AquaticBlueLightGrey,
            "Aquatic Blue & Light Grey",
            new ThemeVariantPalette("Daylight Mist", "#F2F5F8", "#E1E8EF", "#0277BD", "#102027"),
            new ThemeVariantPalette("Night Abyss", "#0E151B", "#18242E", "#4FC3F7", "#E8F1F5")),

        new(
            ThemeFamily.Lavender,
            "Lavender",
            new ThemeVariantPalette("Daylight Lilac", "#F6F3FA", "#EAE2F5", "#6A1B9A", "#1E102B"),
            new ThemeVariantPalette("Night Velvet", "#16121E", "#231C30", "#CE93D8", "#F2ECF8")),

        new(
            ThemeFamily.EmeraldSage,
            "Emerald Sage",
            new ThemeVariantPalette("Daylight Mint", "#F1F6F3", "#E0ECE5", "#1B5E20", "#0E2412"),
            new ThemeVariantPalette("Night Forest", "#0F1713", "#192720", "#81C784", "#E6F2EA")),

        new(
            ThemeFamily.CrimsonSlate,
            "Crimson Slate",
            new ThemeVariantPalette("Daylight Alabaster", "#F7F3F3", "#ECE2E3", "#9A1B2E", "#261013"),
            new ThemeVariantPalette("Night Obsidian", "#171112", "#261C1D", "#EF9A9A", "#F5EBEB"))
    ];

    public static ThemePairDefinition GetPair(ThemeFamily family)
        => Pairs.FirstOrDefault(p => p.Family == family) ?? Pairs[0];
}
