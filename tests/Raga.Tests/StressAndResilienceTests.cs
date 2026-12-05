using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using Raga.Models;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class StressAndResilienceTests : IDisposable
{
    private static readonly string[] MultiFormatExtensions =
    [
        ".mp3", ".flac", ".m4a", ".wav", ".ogg",
        ".opus", ".wma", ".alac", ".aiff", ".ape", ".wv"
    ];

    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _thumbDir;

    public StressAndResilienceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaStressTests_" + Guid.NewGuid().ToString("N"));
        _thumbDir = Path.Combine(_tempDir, "ThumbCache");
        _dbPath = Path.Combine(_tempDir, "raga_stress.db");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_thumbDir);
    }

    [Fact]
    public async Task Bulk7500PlusIncrementalAndQueryLatencyStressTest()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        // 1. Insert 7,500 multi-format tracks in 500-row batch transactions.
        var initialTracks = CreateSyntheticTracks(0, 7500);
        int inserted = await db.UpsertTracksBatchAsync(initialTracks, batchSize: 500);
        Assert.Equal(7500, inserted);

        // 2. Append 500 incremental tracks (total 8,000).
        var incrementalTracks = CreateSyntheticTracks(7500, 500);
        int appended = await db.UpsertTracksBatchAsync(incrementalTracks, batchSize: 500);
        Assert.Equal(500, appended);

        // 3. Remove 200 missing tracks (total 7,800).
        var pathsToRemove = initialTracks.Take(200).Select(static t => t.FilePath).ToList();
        int removed = await db.DeleteTracksByFilePathsBatchAsync(pathsToRemove, batchSize: 500);
        Assert.Equal(200, removed);

        // 4. Verify zero duplicate keys and exact remaining count = 7,800.
        IReadOnlyList<TrackRecord> allTracks = await db.QueryTracksAsync(sortOption: TrackSortOption.SongNameAsc);
        Assert.Equal(7800, allTracks.Count);
        Assert.Equal(7800, allTracks.Select(static t => t.Id).Distinct().Count());
        Assert.Equal(7800, allTracks.Select(static t => t.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // 5. Toggle favorites on a sample of tracks (including matches for Artist_001).
        for (int i = 0; i < 25; i++)
        {
            await db.SetTrackFavoriteAsync(allTracks[i].Id, true);
        }
        foreach (TrackRecord match in allTracks.Where(static t => t.Artist == "Artist_001").Take(5))
        {
            await db.SetTrackFavoriteAsync(match.Id, true);
        }

        // Warm up SQLite connection & page cache before measuring query latency.
        _ = await db.QueryTracksAsync(searchQuery: "Raga", sortOption: TrackSortOption.SongNameAsc);

        // 6. Verify search & sort queries complete in < 150 ms.
        foreach (TrackSortOption sort in Enum.GetValues<TrackSortOption>())
        {
            var sw = Stopwatch.StartNew();
            IReadOnlyList<TrackRecord> sorted = await db.QueryTracksAsync(searchQuery: "Artist_001", sortOption: sort);
            sw.Stop();

            Assert.NotEmpty(sorted);
            Assert.True(sw.ElapsedMilliseconds < 150, $"Sort '{sort}' took {sw.ElapsedMilliseconds} ms (limit: 150 ms).");
        }
    }

    [Fact]
    public async Task CorruptEmptyLongUnicodeAndSqlInjectionResilienceTest()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        string musicRoot = Path.Combine(_tempDir, "Music");
        Directory.CreateDirectory(musicRoot);
        await db.AddWatchedFolderAsync(musicRoot, isDefault: true);

        // 0-byte files across formats
        string zeroMp3 = Path.Combine(musicRoot, "zero.mp3");
        string zeroFlac = Path.Combine(musicRoot, "zero.flac");
        await File.WriteAllBytesAsync(zeroMp3, []);
        await File.WriteAllBytesAsync(zeroFlac, []);

        // Truncated/corrupt headers
        await File.WriteAllBytesAsync(Path.Combine(musicRoot, "truncated.mp3"), [0xFF, 0xFB, 0x90]);
        await File.WriteAllBytesAsync(Path.Combine(musicRoot, "corrupt.flac"), [0x66, 0x4C, 0x61, 0x43, 0x00]);
        await File.WriteAllBytesAsync(Path.Combine(musicRoot, "corrupt.ogg"), [0x4F, 0x67, 0x67, 0x53]);

        // Long Unicode path (~220 chars, safely testable on standard Windows runners) + SQL injection ID3 tags
        string unicodeSubDir = Path.Combine(
            musicRoot,
            "रागा_संगीत_クラシック_🎵_" + new string('अ', 40),
            "अति_दीर्घ_फोल्डर_" + new string('क', 40));
        Directory.CreateDirectory(unicodeSubDir);

        string injectionMp3 = Path.Combine(unicodeSubDir, "sql_injection_song_🎵.mp3");
        const string sqlInjectionTitle = "'; DROP TABLE Tracks; --";
        const string sqlInjectionArtist = "Robert'); DELETE FROM WatchedFolders; --";
        LibraryIndexerTests.CreateMinimalValidMp3(
            injectionMp3,
            sqlInjectionTitle,
            sqlInjectionArtist,
            "100%_Safe'Album",
            2026);

        var indexer = new LibraryIndexerService(db, new ArtworkCacheService(_thumbDir));
        IndexProgress result = await indexer.ScanLibraryAsync();

        Assert.True(result.ProcessedCount >= 1);

        IReadOnlyList<WatchedFolder> folders = await db.GetWatchedFoldersAsync();
        Assert.Single(folders);

        IReadOnlyList<TrackRecord> allRows = await db.QueryTracksAsync();
        Assert.DoesNotContain(allRows, r => string.Equals(r.FilePath, zeroMp3, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allRows, r => string.Equals(r.FilePath, zeroFlac, StringComparison.OrdinalIgnoreCase));

        IReadOnlyList<TrackRecord> tracks = await db.QueryTracksAsync(searchQuery: "DROP TABLE");
        Assert.Single(tracks);
        Assert.Equal(sqlInjectionTitle, tracks[0].Title);
        Assert.Equal(sqlInjectionArtist, tracks[0].Artist);
    }

    private static List<TrackRecord> CreateSyntheticTracks(int startIndex, int count)
    {
        var list = new List<TrackRecord>(count);
        for (int i = 0; i < count; i++)
        {
            int idx = startIndex + i;
            string ext = MultiFormatExtensions[idx % MultiFormatExtensions.Length];
            char letter = (char)('A' + (idx % 26));
            list.Add(new TrackRecord
            {
                FilePath = $@"C:\SyntheticMusic\{letter}\Raga_Track_{idx:D5}{ext}",
                Title = $"{letter}_Raga_Song_{idx:D5}",
                Artist = $"Artist_{idx % 120:D3}",
                Album = $"Album_{idx % 200:D3}",
                Year = 1985 + (idx % 42),
                DurationMs = 180_000 + (idx % 120_000),
                IsFavorite = false,
                DateAdded = 1_700_000_000 + idx,
                LastModifiedTicks = 638_000_000_000_000_000L + idx
            });
        }
        return list;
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
