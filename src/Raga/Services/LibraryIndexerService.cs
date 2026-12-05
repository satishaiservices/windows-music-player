using System.IO;
using Raga.Models;

namespace Raga.Services;

public sealed class LibraryIndexerService
{
    private readonly LibraryDatabase _database;
    private readonly ArtworkCacheService _artworkCache;
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    public LibraryIndexerService(LibraryDatabase database, ArtworkCacheService artworkCache)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _artworkCache = artworkCache ?? throw new ArgumentNullException(nameof(artworkCache));
    }

    public event EventHandler<IndexProgress>? ProgressChanged;
    public event EventHandler? StageOneCompleted;
    public event EventHandler<string>? ArtworkCached;

    public async Task<IndexProgress> ScanLibraryAsync(
        IProgress<IndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _scanLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                () => ExecuteTwoStageScanAsync(progress, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    private async Task<IndexProgress> ExecuteTwoStageScanAsync(
        IProgress<IndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        void Report(IndexProgress state)
        {
            progress?.Report(state);
            ProgressChanged?.Invoke(this, state);
        }

        Report(new IndexProgress
        {
            Stage = "Discovering",
            IsScanning = true,
            StatusMessage = "Scanning watched folders..."
        });

        IReadOnlyList<WatchedFolder> watchedFolders = await _database.GetWatchedFoldersAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, long> existingModifiedMap = await _database.GetTrackModifiedTicksMapAsync(cancellationToken).ConfigureAwait(false);

        var discoveredPaths = new List<string>();
        var discoveredSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var enumerationOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        foreach (WatchedFolder folder in watchedFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!AppPaths.TryNormalizeFolderPath(folder.FolderPath, out string canonicalFolder) ||
                !Directory.Exists(canonicalFolder))
            {
                continue;
            }

            try
            {
                foreach (string candidateFile in Directory.EnumerateFiles(canonicalFolder, "*", enumerationOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!AudioMetadataReader.IsSupportedAudioFile(candidateFile))
                    {
                        continue;
                    }

                    if (!AppPaths.TryNormalizeFilePath(candidateFile, out string canonicalFile))
                    {
                        continue;
                    }

                    if (discoveredSet.Add(canonicalFile))
                    {
                        discoveredPaths.Add(canonicalFile);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable root folders without interrupting other watched folders.
            }
        }

        int discoveredCount = discoveredPaths.Count;
        int processedCount = 0;
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var tracksToUpsert = new List<TrackRecord>(LibraryDatabase.DefaultBatchSize);
        var artworkQueue = new List<(string FilePath, bool ForceRefresh)>();

        Report(new IndexProgress
        {
            Stage = "Indexing",
            DiscoveredCount = discoveredCount,
            IsScanning = true,
            StatusMessage = $"Discovered {discoveredCount} audio files. Indexing metadata..."
        });

        foreach (string filePath in discoveredPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var info = new FileInfo(filePath);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.Directory) || info.Length <= 0)
                {
                    continue;
                }

                long currentTicks = info.LastWriteTimeUtc.Ticks;
                if (existingModifiedMap.TryGetValue(filePath, out long recordedTicks) && recordedTicks == currentTicks)
                {
                    processedCount++;
                    if (!_artworkCache.HasCachedThumbnail(filePath))
                    {
                        artworkQueue.Add((filePath, false));
                    }
                    continue;
                }

                TrackRecord? record = AudioMetadataReader.TryReadTrackMetadata(filePath, nowUnix);
                if (record is null)
                {
                    continue;
                }

                tracksToUpsert.Add(record);
                artworkQueue.Add((filePath, true));
                processedCount++;

                if (tracksToUpsert.Count >= LibraryDatabase.DefaultBatchSize)
                {
                    await _database.UpsertTracksBatchAsync(tracksToUpsert, LibraryDatabase.DefaultBatchSize, cancellationToken)
                        .ConfigureAwait(false);
                    tracksToUpsert.Clear();

                    Report(new IndexProgress
                    {
                        Stage = "Indexing",
                        DiscoveredCount = discoveredCount,
                        ProcessedCount = processedCount,
                        IsScanning = true,
                        StatusMessage = $"Indexed {processedCount} / {discoveredCount} tracks..."
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Safely skip inaccessible files.
            }
        }

        if (tracksToUpsert.Count > 0)
        {
            await _database.UpsertTracksBatchAsync(tracksToUpsert, LibraryDatabase.DefaultBatchSize, cancellationToken)
                .ConfigureAwait(false);
            tracksToUpsert.Clear();
        }

        // Remove orphaned records whose files no longer exist on disk.
        var orphanedPaths = new List<string>();
        foreach (string existingPath in existingModifiedMap.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!discoveredSet.Contains(existingPath) && !File.Exists(existingPath))
            {
                orphanedPaths.Add(existingPath);
            }
        }

        int removedCount = 0;
        if (orphanedPaths.Count > 0)
        {
            Report(new IndexProgress
            {
                Stage = "Cleaning",
                DiscoveredCount = discoveredCount,
                ProcessedCount = processedCount,
                IsScanning = true,
                StatusMessage = $"Removing {orphanedPaths.Count} orphaned records..."
            });

            removedCount = await _database.DeleteTracksByFilePathsBatchAsync(
                orphanedPaths,
                LibraryDatabase.DefaultBatchSize,
                cancellationToken).ConfigureAwait(false);

            foreach (string orphan in orphanedPaths)
            {
                _artworkCache.DeleteCachedThumbnail(orphan);
            }
        }

        StageOneCompleted?.Invoke(this, EventArgs.Empty);

        // Stage 2: Asynchronous embedded artwork extraction & 128x128 WIC caching off the UI thread.
        int artworkCachedCount = 0;
        if (artworkQueue.Count > 0)
        {
            Report(new IndexProgress
            {
                Stage = "Artwork",
                DiscoveredCount = discoveredCount,
                ProcessedCount = processedCount,
                RemovedCount = removedCount,
                IsScanning = true,
                StatusMessage = $"Caching album artwork (0 / {artworkQueue.Count})..."
            });

            int maxParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            await Parallel.ForEachAsync(
                artworkQueue,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxParallelism,
                    CancellationToken = cancellationToken
                },
                async (item, ct) =>
                {
                    string? cachedPath = await _artworkCache
                        .ExtractAndCacheThumbnailAsync(item.FilePath, item.ForceRefresh, ct)
                        .ConfigureAwait(false);

                    if (!string.IsNullOrEmpty(cachedPath))
                    {
                        int current = Interlocked.Increment(ref artworkCachedCount);
                        ArtworkCached?.Invoke(this, item.FilePath);

                        if (current % 25 == 0)
                        {
                            Report(new IndexProgress
                            {
                                Stage = "Artwork",
                                DiscoveredCount = discoveredCount,
                                ProcessedCount = processedCount,
                                RemovedCount = removedCount,
                                ArtworkCachedCount = current,
                                IsScanning = true,
                                StatusMessage = $"Cached {current} album thumbnails..."
                            });
                        }
                    }
                }).ConfigureAwait(false);
        }

        var completed = new IndexProgress
        {
            Stage = "Completed",
            DiscoveredCount = discoveredCount,
            ProcessedCount = processedCount,
            RemovedCount = removedCount,
            ArtworkCachedCount = artworkCachedCount,
            IsScanning = false,
            StatusMessage = $"Library ready: {processedCount} tracks, {removedCount} removed, {artworkCachedCount} thumbnails cached."
        };

        Report(completed);
        return completed;
    }
}
