using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace Raga.Services;

public sealed class ArtworkCacheService
{
    public const int ThumbnailPixelSize = 128;
    private const int MaxInMemoryBitmapCount = 300;
    private readonly string _thumbCacheDirectory;
    private readonly object _lruLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Bitmap)>> _lruMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, BitmapImage Bitmap)> _lruList = new();

    public ArtworkCacheService(string? thumbCacheDirectory = null)
    {
        _thumbCacheDirectory = string.IsNullOrWhiteSpace(thumbCacheDirectory)
            ? AppPaths.ThumbCacheDirectory
            : Path.GetFullPath(thumbCacheDirectory);
    }

    public string ThumbCacheDirectory => _thumbCacheDirectory;

    public string GetCacheFilePath(string canonicalFilePath)
    {
        string normalized = AppPaths.TryNormalizeFilePath(canonicalFilePath, out string path)
            ? path
            : canonicalFilePath;

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string hexKey = Convert.ToHexString(hash).ToLowerInvariant();
        return Path.Combine(_thumbCacheDirectory, $"{hexKey}.png");
    }

    public bool HasCachedThumbnail(string canonicalFilePath)
    {
        string cachePath = GetCacheFilePath(canonicalFilePath);
        return File.Exists(cachePath);
    }

    public Task<string?> ExtractAndCacheThumbnailAsync(
        string filePath,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ExtractAndCacheThumbnailCore(filePath, forceRefresh, cancellationToken), cancellationToken);
    }

    public BitmapImage? LoadCachedBitmap(string canonicalFilePath)
    {
        string cachePath = GetCacheFilePath(canonicalFilePath);

        lock (_lruLock)
        {
            if (_lruMap.TryGetValue(cachePath, out var existingNode))
            {
                _lruList.Remove(existingNode);
                _lruList.AddFirst(existingNode);
                return existingNode.Value.Bitmap;
            }
        }

        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            lock (_lruLock)
            {
                if (_lruMap.TryGetValue(cachePath, out var dupNode))
                {
                    _lruList.Remove(dupNode);
                    _lruList.AddFirst(dupNode);
                }
                else
                {
                    var node = new LinkedListNode<(string Key, BitmapImage Bitmap)>((cachePath, bitmap));
                    _lruList.AddFirst(node);
                    _lruMap[cachePath] = node;

                    while (_lruList.Count > MaxInMemoryBitmapCount && _lruList.Last is not null)
                    {
                        var last = _lruList.Last;
                        _lruList.RemoveLast();
                        _lruMap.Remove(last.Value.Key);
                    }
                }
            }

            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public void DeleteCachedThumbnail(string canonicalFilePath)
    {
        try
        {
            string cachePath = GetCacheFilePath(canonicalFilePath);
            lock (_lruLock)
            {
                if (_lruMap.TryGetValue(cachePath, out var node))
                {
                    _lruList.Remove(node);
                    _lruMap.Remove(cachePath);
                }
            }

            if (File.Exists(cachePath))
            {
                File.Delete(cachePath);
            }
        }
        catch
        {
            // Ignore cache cleanup errors.
        }
    }

    private string? ExtractAndCacheThumbnailCore(
        string rawFilePath,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!AppPaths.TryNormalizeFilePath(rawFilePath, out string canonicalPath))
        {
            return null;
        }

        Directory.CreateDirectory(_thumbCacheDirectory);
        string cachePath = GetCacheFilePath(canonicalPath);
        if (!forceRefresh && File.Exists(cachePath))
        {
            return cachePath;
        }

        byte[]? pictureBytes = TryExtractEmbeddedPictureBytes(canonicalPath);
        if (pictureBytes is null || pictureBytes.Length == 0)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var inputStream = new MemoryStream(pictureBytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = inputStream;
            bitmap.DecodePixelWidth = ThumbnailPixelSize;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.EndInit();
            bitmap.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            string tempPath = $"{cachePath}.{Environment.CurrentManagedThreadId}.tmp";
            try
            {
                using (var outputStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    encoder.Save(outputStream);
                }

                File.Move(tempPath, cachePath, overwrite: true);
                return cachePath;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore */ }
                }
            }
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryExtractEmbeddedPictureBytes(string canonicalPath)
    {
        try
        {
            var fileInfo = new FileInfo(canonicalPath);
            if (!fileInfo.Exists || fileInfo.Length <= 0)
            {
                return null;
            }

            using TagLib.File tagFile = TagLib.File.Create(canonicalPath);
            TagLib.IPicture[]? pictures = tagFile.Tag?.Pictures;
            if (pictures is null || pictures.Length == 0)
            {
                return null;
            }

            TagLib.IPicture? chosen = pictures.FirstOrDefault(static p =>
                p.Type == TagLib.PictureType.FrontCover && p.Data is { Count: > 0 })
                ?? pictures.FirstOrDefault(static p => p.Data is { Count: > 0 });

            return chosen?.Data?.Data;
        }
        catch
        {
            return null;
        }
    }
}
