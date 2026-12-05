using System.IO;
using Microsoft.Data.Sqlite;
using Raga.Models;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class LibraryDatabaseTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public LibraryDatabaseTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "raga_library.db");
    }

    [Fact]
    public async Task InitializeAsync_CreatesSchemaIndexesAndWalPragma()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        await using var conn = new SqliteConnection($"Data Source={_dbPath}");
        await conn.OpenAsync();

        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA journal_mode;";
            string? mode = (await pragmaCmd.ExecuteScalarAsync())?.ToString();
            Assert.Equal("wal", mode, StringComparer.OrdinalIgnoreCase);
        }

        var indexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'Tracks';";
            await using var reader = await idxCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                indexNames.Add(reader.GetString(0));
            }
        }

        Assert.True(indexNames.Contains("IX_Tracks_Title"));
        Assert.True(indexNames.Contains("IX_Tracks_Artist"));
        Assert.True(indexNames.Contains("IX_Tracks_Album"));
        Assert.True(indexNames.Contains("IX_Tracks_Year"));
        Assert.True(indexNames.Contains("IX_Tracks_IsFavorite"));
    }

    [Fact]
    public async Task SeedDefaultWatchedFolder_OnlySeedsOnFirstLaunch()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        string musicDir = Path.Combine(_tempDir, "MyMusic");
        Directory.CreateDirectory(musicDir);

        await db.SeedDefaultWatchedFolderOnFirstLaunchAsync(musicDir);
        IReadOnlyList<WatchedFolder> initialFolders = await db.GetWatchedFoldersAsync();
        Assert.Single(initialFolders);
        Assert.True(initialFolders[0].IsDefault);
        Assert.Equal(Path.GetFullPath(musicDir), initialFolders[0].FolderPath);

        // User removes default folder; subsequent launch should NOT silently re-seed it.
        Assert.True(await db.RemoveWatchedFolderAsync(initialFolders[0].Id));
        await db.SeedDefaultWatchedFolderOnFirstLaunchAsync(musicDir);
        IReadOnlyList<WatchedFolder> afterRemoval = await db.GetWatchedFoldersAsync();
        Assert.Empty(afterRemoval);
    }

    [Fact]
    public async Task UpsertTracksBatch_HandlesChunkingAndSqlInjectionSafeTags()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        var tracks = new List<TrackRecord>();
        for (int i = 0; i < 1250; i++)
        {
            tracks.Add(new TrackRecord
            {
                FilePath = Path.Combine(_tempDir, $"track_{i:D4}.mp3"),
                Title = i == 0 ? "Robert'); DROP TABLE Tracks; --" : $"Track {i}",
                Artist = i == 0 ? "100%_Evil'Artist" : $"Artist {i % 10}",
                Album = "Album 'Test'",
                Year = 2024,
                DurationMs = 180_000 + i,
                IsFavorite = false,
                DateAdded = 1_700_000_000,
                LastModifiedTicks = 100 + i
            });
        }

        int upserted = await db.UpsertTracksBatchAsync(tracks, batchSize: 500);
        Assert.Equal(1250, upserted);

        // Mark track 0 favorite, then upsert again and verify IsFavorite & DateAdded are preserved.
        IReadOnlyList<TrackRecord> injectionMatch = await db.QueryTracksAsync("DROP TABLE");
        Assert.Single(injectionMatch);
        await db.SetTrackFavoriteAsync(injectionMatch[0].Id, true);

        tracks[0].Title = "Updated Title";
        tracks[0].DateAdded = 9_999_999_999;
        await db.UpsertTracksBatchAsync([tracks[0]], batchSize: 500);

        IReadOnlyList<TrackRecord> favorites = await db.QueryTracksAsync(favoritesOnly: true);
        Assert.Single(favorites);
        Assert.Equal("Updated Title", favorites[0].Title);
        Assert.Equal(1_700_000_000, favorites[0].DateAdded);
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
