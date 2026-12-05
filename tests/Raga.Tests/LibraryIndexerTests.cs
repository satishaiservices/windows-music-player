using System.IO;
using Microsoft.Data.Sqlite;
using Raga.Models;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class LibraryIndexerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _musicDir;
    private readonly string _dbPath;
    private readonly string _thumbDir;

    public LibraryIndexerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaIndexerTests_" + Guid.NewGuid().ToString("N"));
        _musicDir = Path.Combine(_tempDir, "Music");
        _thumbDir = Path.Combine(_tempDir, "ThumbCache");
        _dbPath = Path.Combine(_tempDir, "raga_library.db");

        Directory.CreateDirectory(_musicDir);
        Directory.CreateDirectory(_thumbDir);
    }

    [Fact]
    public void SupportedExtensions_ContainsAllExpectedAudioFormats()
    {
        string[] expected =
        [
            ".mp3", ".flac", ".m4a", ".aac", ".wav", ".ogg",
            ".opus", ".amr", ".3gp", ".wma", ".alac", ".aiff",
            ".ape", ".wv"
        ];

        foreach (string ext in expected)
        {
            Assert.True(AudioMetadataReader.SupportedExtensions.Contains(ext), $"Expected extension {ext} to be supported.");
        }
    }

    [Fact]
    public async Task ScanLibraryAsync_IndexesValidAudio_SkipsZeroByte_AndRemovesOrphans()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();
        await db.AddWatchedFolderAsync(_musicDir, isDefault: true);

        string validMp3 = Path.Combine(_musicDir, "sample.mp3");
        CreateMinimalValidMp3(validMp3, "Raga Bhairav", "Pandit Test", "Morning Ragas", 2025);

        string zeroByteMp3 = Path.Combine(_musicDir, "empty.mp3");
        await File.WriteAllBytesAsync(zeroByteMp3, []);

        string corruptMp3 = Path.Combine(_musicDir, "corrupt.mp3");
        await File.WriteAllBytesAsync(corruptMp3, [0x01, 0x02, 0x03, 0x04]);

        var artworkCache = new ArtworkCacheService(_thumbDir);
        var indexer = new LibraryIndexerService(db, artworkCache);

        IndexProgress firstScan = await indexer.ScanLibraryAsync();
        Assert.Equal(1, firstScan.ProcessedCount);

        IReadOnlyList<TrackRecord> tracks = await db.QueryTracksAsync();
        Assert.Single(tracks);
        Assert.Equal("Raga Bhairav", tracks[0].Title);
        Assert.Equal("Pandit Test", tracks[0].Artist);
        Assert.Equal("Morning Ragas", tracks[0].Album);
        Assert.Equal(2025, tracks[0].Year);

        // Delete the file from disk and re-scan -> orphaned record must be removed.
        File.Delete(validMp3);
        IndexProgress secondScan = await indexer.ScanLibraryAsync();
        Assert.Equal(1, secondScan.RemovedCount);

        IReadOnlyList<TrackRecord> afterDelete = await db.QueryTracksAsync();
        Assert.Empty(afterDelete);
    }

    [Fact]
    public async Task FolderManagerService_AddsPickedFolderAndNormalizesPath()
    {
        var db = new LibraryDatabase(_dbPath);
        await db.InitializeAsync();

        string extraFolder = Path.Combine(_tempDir, "ExternalDriveMusic");
        Directory.CreateDirectory(extraFolder);

        var picker = new StubFolderPicker(extraFolder + Path.DirectorySeparatorChar);
        var folderManager = new FolderManagerService(db, picker);

        WatchedFolder? added = await folderManager.AddFolderInteractiveAsync();
        Assert.NotNull(added);
        Assert.Equal(Path.GetFullPath(extraFolder), added.FolderPath);
    }

    internal static void CreateMinimalValidMp3(
        string filePath,
        string title,
        string artist,
        string album,
        uint year)
    {
        // Four MPEG-1 Layer III 128kbps 44.1kHz frames (417 bytes per frame).
        const int frameSize = 417;
        byte[] rawFrames = new byte[frameSize * 4];
        for (int f = 0; f < 4; f++)
        {
            int offset = f * frameSize;
            rawFrames[offset] = 0xFF;
            rawFrames[offset + 1] = 0xFB;
            rawFrames[offset + 2] = 0x90;
            rawFrames[offset + 3] = 0x00;
        }

        File.WriteAllBytes(filePath, rawFrames);

        using TagLib.File tagFile = TagLib.File.Create(filePath);
        tagFile.Tag.Title = title;
        tagFile.Tag.Performers = [artist];
        tagFile.Tag.Album = album;
        tagFile.Tag.Year = year;
        tagFile.Save();
    }

    private sealed class StubFolderPicker(string? selectedPath) : IFolderPicker
    {
        public string? PickFolder(string title, string? initialDirectory = null) => selectedPath;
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
