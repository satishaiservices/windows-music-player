using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using Raga.Models;

namespace Raga.Services;

public sealed class LibraryDatabase
{
    public const int DefaultBatchSize = 500;
    private const string InitialFolderSeededKey = "InitialFolderSeeded";

    private readonly string _databasePath;
    private readonly string _connectionString;

    public LibraryDatabase(string? databasePath = null)
    {
        _databasePath = string.IsNullOrWhiteSpace(databasePath)
            ? AppPaths.DatabasePath
            : Path.GetFullPath(databasePath);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
    }

    public string DatabasePath => _databasePath;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        EnsureDatabaseDirectoryExists();

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS Tracks (
                Id INTEGER PRIMARY KEY,
                FilePath TEXT UNIQUE NOT NULL,
                Title TEXT,
                Artist TEXT,
                Album TEXT,
                Year INTEGER,
                DurationMs INTEGER,
                IsFavorite INTEGER DEFAULT 0,
                DateAdded INTEGER,
                LastModifiedTicks INTEGER
            );

            CREATE TABLE IF NOT EXISTS WatchedFolders (
                Id INTEGER PRIMARY KEY,
                FolderPath TEXT UNIQUE NOT NULL,
                IsDefault INTEGER DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS AppMetadata (
                Key TEXT PRIMARY KEY,
                Value TEXT
            );

            CREATE INDEX IF NOT EXISTS IX_Tracks_Title ON Tracks (Title);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Artist ON Tracks (Artist);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Album ON Tracks (Album);
            CREATE INDEX IF NOT EXISTS IX_Tracks_Year ON Tracks (Year);
            CREATE INDEX IF NOT EXISTS IX_Tracks_IsFavorite ON Tracks (IsFavorite);
            """;

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SeedDefaultWatchedFolderOnFirstLaunchAsync(
        string? defaultFolderPath = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var checkCmd = connection.CreateCommand())
        {
            checkCmd.Transaction = transaction;
            checkCmd.CommandText = "SELECT Value FROM AppMetadata WHERE Key = @Key LIMIT 1;";
            checkCmd.Parameters.AddWithValue("@Key", InitialFolderSeededKey);
            object? existing = await checkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (existing is string str && string.Equals(str, "1", StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        string candidate = string.IsNullOrWhiteSpace(defaultFolderPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
            : defaultFolderPath;

        if (AppPaths.TryNormalizeFolderPath(candidate, out string canonicalFolder))
        {
            await using var insertFolderCmd = connection.CreateCommand();
            insertFolderCmd.Transaction = transaction;
            insertFolderCmd.CommandText = """
                INSERT INTO WatchedFolders (FolderPath, IsDefault)
                VALUES (@FolderPath, 1)
                ON CONFLICT(FolderPath) DO UPDATE SET IsDefault = 1;
                """;
            insertFolderCmd.Parameters.AddWithValue("@FolderPath", canonicalFolder);
            await insertFolderCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var markSeededCmd = connection.CreateCommand())
        {
            markSeededCmd.Transaction = transaction;
            markSeededCmd.CommandText = """
                INSERT INTO AppMetadata (Key, Value)
                VALUES (@Key, @Value)
                ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
                """;
            markSeededCmd.Parameters.AddWithValue("@Key", InitialFolderSeededKey);
            markSeededCmd.Parameters.AddWithValue("@Value", "1");
            await markSeededCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WatchedFolder>> GetWatchedFoldersAsync(CancellationToken cancellationToken = default)
    {
        var folders = new List<WatchedFolder>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, FolderPath, IsDefault
            FROM WatchedFolders
            ORDER BY IsDefault DESC, FolderPath COLLATE NOCASE ASC;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            folders.Add(new WatchedFolder
            {
                Id = reader.GetInt64(0),
                FolderPath = reader.GetString(1),
                IsDefault = reader.GetInt64(2) != 0
            });
        }

        return folders;
    }

    public async Task<WatchedFolder> AddWatchedFolderAsync(
        string folderPath,
        bool isDefault = false,
        CancellationToken cancellationToken = default)
    {
        if (!AppPaths.TryNormalizeFolderPath(folderPath, out string canonicalPath))
        {
            throw new ArgumentException("Invalid folder path.", nameof(folderPath));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO WatchedFolders (FolderPath, IsDefault)
            VALUES (@FolderPath, @IsDefault)
            ON CONFLICT(FolderPath) DO UPDATE SET
                IsDefault = CASE WHEN WatchedFolders.IsDefault = 1 OR excluded.IsDefault = 1 THEN 1 ELSE 0 END;

            SELECT Id, FolderPath, IsDefault
            FROM WatchedFolders
            WHERE FolderPath = @FolderPath
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("@FolderPath", canonicalPath);
        command.Parameters.AddWithValue("@IsDefault", isDefault ? 1 : 0);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new WatchedFolder
            {
                Id = reader.GetInt64(0),
                FolderPath = reader.GetString(1),
                IsDefault = reader.GetInt64(2) != 0
            };
        }

        throw new InvalidOperationException("Failed to retrieve inserted watched folder.");
    }

    public async Task<bool> RemoveWatchedFolderAsync(long folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM WatchedFolders WHERE Id = @Id;";
        command.Parameters.AddWithValue("@Id", folderId);
        int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

    public async Task<Dictionary<string, long>> GetTrackModifiedTicksMapAsync(CancellationToken cancellationToken = default)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT FilePath, COALESCE(LastModifiedTicks, 0) FROM Tracks;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string filePath = reader.GetString(0);
            long ticks = reader.GetInt64(1);
            map[filePath] = ticks;
        }

        return map;
    }

    public async Task<int> UpsertTracksBatchAsync(
        IReadOnlyList<TrackRecord> tracks,
        int batchSize = DefaultBatchSize,
        CancellationToken cancellationToken = default)
    {
        if (tracks.Count == 0)
        {
            return 0;
        }

        int effectiveBatchSize = batchSize > 0 ? batchSize : DefaultBatchSize;
        int totalUpserted = 0;

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        for (int offset = 0; offset < tracks.Count; offset += effectiveBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(effectiveBatchSize, tracks.Count - offset);

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Tracks (FilePath, Title, Artist, Album, Year, DurationMs, IsFavorite, DateAdded, LastModifiedTicks)
                VALUES (@FilePath, @Title, @Artist, @Album, @Year, @DurationMs, @IsFavorite, @DateAdded, @LastModifiedTicks)
                ON CONFLICT(FilePath) DO UPDATE SET
                    Title = excluded.Title,
                    Artist = excluded.Artist,
                    Album = excluded.Album,
                    Year = excluded.Year,
                    DurationMs = excluded.DurationMs,
                    LastModifiedTicks = excluded.LastModifiedTicks;
                """;

            var pFilePath = command.Parameters.Add("@FilePath", SqliteType.Text);
            var pTitle = command.Parameters.Add("@Title", SqliteType.Text);
            var pArtist = command.Parameters.Add("@Artist", SqliteType.Text);
            var pAlbum = command.Parameters.Add("@Album", SqliteType.Text);
            var pYear = command.Parameters.Add("@Year", SqliteType.Integer);
            var pDurationMs = command.Parameters.Add("@DurationMs", SqliteType.Integer);
            var pIsFavorite = command.Parameters.Add("@IsFavorite", SqliteType.Integer);
            var pDateAdded = command.Parameters.Add("@DateAdded", SqliteType.Integer);
            var pLastModifiedTicks = command.Parameters.Add("@LastModifiedTicks", SqliteType.Integer);

            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            for (int i = 0; i < count; i++)
            {
                TrackRecord track = tracks[offset + i];
                pFilePath.Value = track.FilePath;
                pTitle.Value = (object?)track.Title ?? DBNull.Value;
                pArtist.Value = (object?)track.Artist ?? DBNull.Value;
                pAlbum.Value = (object?)track.Album ?? DBNull.Value;
                pYear.Value = track.Year.HasValue ? track.Year.Value : DBNull.Value;
                pDurationMs.Value = track.DurationMs;
                pIsFavorite.Value = track.IsFavorite ? 1 : 0;
                pDateAdded.Value = track.DateAdded;
                pLastModifiedTicks.Value = track.LastModifiedTicks;

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                totalUpserted++;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return totalUpserted;
    }

    public async Task<int> DeleteTracksByFilePathsBatchAsync(
        IReadOnlyList<string> filePaths,
        int batchSize = DefaultBatchSize,
        CancellationToken cancellationToken = default)
    {
        if (filePaths.Count == 0)
        {
            return 0;
        }

        int effectiveBatchSize = batchSize > 0 ? batchSize : DefaultBatchSize;
        int totalDeleted = 0;

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        for (int offset = 0; offset < filePaths.Count; offset += effectiveBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(effectiveBatchSize, filePaths.Count - offset);

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM Tracks WHERE FilePath = @FilePath;";

            var pFilePath = command.Parameters.Add("@FilePath", SqliteType.Text);
            await command.PrepareAsync(cancellationToken).ConfigureAwait(false);

            for (int i = 0; i < count; i++)
            {
                pFilePath.Value = filePaths[offset + i];
                totalDeleted += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return totalDeleted;
    }

    public async Task<IReadOnlyList<TrackRecord>> QueryTracksAsync(
        string? searchQuery = null,
        bool favoritesOnly = false,
        TrackSortOption sortOption = TrackSortOption.SongNameAsc,
        CancellationToken cancellationToken = default)
    {
        var results = new List<TrackRecord>();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var sql = new StringBuilder("""
            SELECT Id, FilePath, Title, Artist, Album, Year, DurationMs, IsFavorite, DateAdded, LastModifiedTicks
            FROM Tracks
            WHERE 1 = 1
            """);

        if (favoritesOnly || sortOption == TrackSortOption.FavoritesOnly)
        {
            sql.Append(" AND IsFavorite = 1");
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            string escaped = EscapeLikePattern(searchQuery.Trim());
            string pattern = $"%{escaped}%";
            sql.Append("""
                 AND (
                    Title LIKE @Search ESCAPE '\' COLLATE NOCASE OR
                    Artist LIKE @Search ESCAPE '\' COLLATE NOCASE OR
                    Album LIKE @Search ESCAPE '\' COLLATE NOCASE
                )
                """);
            command.Parameters.AddWithValue("@Search", pattern);
        }

        string orderByClause = sortOption switch
        {
            TrackSortOption.SongNameDesc => " ORDER BY COALESCE(Title, '') COLLATE NOCASE DESC, COALESCE(Artist, '') COLLATE NOCASE ASC;",
            TrackSortOption.Artist => " ORDER BY COALESCE(Artist, '') COLLATE NOCASE ASC, COALESCE(Album, '') COLLATE NOCASE ASC, COALESCE(Title, '') COLLATE NOCASE ASC;",
            TrackSortOption.Album => " ORDER BY COALESCE(Album, '') COLLATE NOCASE ASC, COALESCE(Title, '') COLLATE NOCASE ASC;",
            TrackSortOption.ReleaseYearNewest => " ORDER BY (Year IS NULL) ASC, Year DESC, COALESCE(Title, '') COLLATE NOCASE ASC;",
            TrackSortOption.ReleaseYearOldest => " ORDER BY (Year IS NULL) ASC, Year ASC, COALESCE(Title, '') COLLATE NOCASE ASC;",
            _ => " ORDER BY COALESCE(Title, '') COLLATE NOCASE ASC, COALESCE(Artist, '') COLLATE NOCASE ASC;"
        };

        sql.Append(orderByClause);
        command.CommandText = sql.ToString();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new TrackRecord
            {
                Id = reader.GetInt64(0),
                FilePath = reader.GetString(1),
                Title = reader.IsDBNull(2) ? null : reader.GetString(2),
                Artist = reader.IsDBNull(3) ? null : reader.GetString(3),
                Album = reader.IsDBNull(4) ? null : reader.GetString(4),
                Year = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                DurationMs = reader.IsDBNull(6) ? 0L : reader.GetInt64(6),
                IsFavorite = !reader.IsDBNull(7) && reader.GetInt64(7) != 0,
                DateAdded = reader.IsDBNull(8) ? 0L : reader.GetInt64(8),
                LastModifiedTicks = reader.IsDBNull(9) ? 0L : reader.GetInt64(9)
            });
        }

        return results;
    }

    public async Task SetTrackFavoriteAsync(long trackId, bool isFavorite, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Tracks SET IsFavorite = @IsFavorite WHERE Id = @Id;";
        command.Parameters.AddWithValue("@IsFavorite", isFavorite ? 1 : 0);
        command.Parameters.AddWithValue("@Id", trackId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var pragmaCommand = connection.CreateCommand();
        pragmaCommand.CommandText = """
            PRAGMA synchronous=NORMAL;
            PRAGMA foreign_keys=ON;
            PRAGMA busy_timeout=5000;
            """;
        await pragmaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return connection;
    }

    private void EnsureDatabaseDirectoryExists()
    {
        string? dir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static string EscapeLikePattern(string input)
    {
        return input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
    }
}
