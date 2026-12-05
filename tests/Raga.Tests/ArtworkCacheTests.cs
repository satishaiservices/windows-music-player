using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Raga.Services;
using Xunit;

namespace Raga.Tests;

public sealed class ArtworkCacheTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _thumbDir;

    public ArtworkCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RagaArtworkTests_" + Guid.NewGuid().ToString("N"));
        _thumbDir = Path.Combine(_tempDir, "ThumbCache");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_thumbDir);
    }

    [Fact]
    public async Task ExtractAndCacheThumbnailAsync_DownsamplesTo128PxAndKeysBySha256()
    {
        string mp3Path = Path.Combine(_tempDir, "cover_track.mp3");
        LibraryIndexerTests.CreateMinimalValidMp3(mp3Path, "Artwork Track", "Artist", "Album", 2025);

        byte[] png256 = CreateSolidPngBytes(256, 256);
        using (TagLib.File tagFile = TagLib.File.Create(mp3Path))
        {
            tagFile.Tag.Pictures =
            [
                new TagLib.Picture(new TagLib.ByteVector(png256))
                {
                    Type = TagLib.PictureType.FrontCover,
                    MimeType = "image/png"
                }
            ];
            tagFile.Save();
        }

        var service = new ArtworkCacheService(_thumbDir);
        string? cachedPath = await service.ExtractAndCacheThumbnailAsync(mp3Path);

        Assert.NotNull(cachedPath);
        Assert.True(File.Exists(cachedPath));

        string canonical = Path.GetFullPath(mp3Path);
        string expectedHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        Assert.Equal(Path.Combine(_thumbDir, $"{expectedHex}.png"), cachedPath);

        BitmapImage? loaded = service.LoadCachedBitmap(canonical);
        Assert.NotNull(loaded);
        Assert.Equal(128, loaded.PixelWidth);
        Assert.Equal(128, loaded.PixelHeight);
    }

    private static byte[] CreateSolidPngBytes(int width, int height)
    {
        var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x80;
            pixels[i + 1] = 0x40;
            pixels[i + 2] = 0x20;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, width * 4, 0);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }
}
