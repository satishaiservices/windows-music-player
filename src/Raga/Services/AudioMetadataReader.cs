using System.Collections.Frozen;
using System.IO;
using Raga.Models;

namespace Raga.Services;

public static class AudioMetadataReader
{
    public static readonly FrozenSet<string> SupportedExtensions = FrozenSet.ToFrozenSet(
        [
            ".mp3", ".flac", ".m4a", ".aac", ".wav", ".ogg",
            ".opus", ".amr", ".3gp", ".wma", ".alac", ".aiff",
            ".ape", ".wv"
        ],
        StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedAudioFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        string ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
    }

    public static TrackRecord? TryReadTrackMetadata(string rawFilePath, long dateAddedUnixSeconds)
    {
        if (!AppPaths.TryNormalizeFilePath(rawFilePath, out string canonicalPath))
        {
            return null;
        }

        if (!IsSupportedAudioFile(canonicalPath))
        {
            return null;
        }

        try
        {
            var fileInfo = new FileInfo(canonicalPath);
            if (!fileInfo.Exists || fileInfo.Attributes.HasFlag(FileAttributes.Directory) || fileInfo.Length <= 0)
            {
                return null;
            }

            // Confirm the file can actually be opened for reading before invoking TagLibSharp.
            using (var stream = new FileStream(canonicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (stream.Length <= 0)
                {
                    return null;
                }
            }

            long lastModifiedTicks = fileInfo.LastWriteTimeUtc.Ticks;
            string fallbackTitle = Path.GetFileNameWithoutExtension(canonicalPath);

            try
            {
                using TagLib.File tagFile = TagLib.File.Create(canonicalPath);
                TagLib.Tag? tag = tagFile.Tag;
                long durationMs = tagFile.Properties is not null
                    ? Math.Max(0L, (long)tagFile.Properties.Duration.TotalMilliseconds)
                    : 0L;

                if (tagFile.PossiblyCorrupt ||
                    (durationMs <= 0 && string.IsNullOrWhiteSpace(tag?.Title)))
                {
                    return null;
                }

                string? title = CleanTagValue(tag?.Title) ?? fallbackTitle;
                string? artist = CleanTagValue(tag?.FirstPerformer)
                    ?? JoinCleanValues(tag?.Performers)
                    ?? CleanTagValue(tag?.FirstAlbumArtist)
                    ?? "Unknown Artist";
                string? album = CleanTagValue(tag?.Album) ?? "Unknown Album";
                int? year = tag is not null && tag.Year is > 0 and <= 9999
                    ? (int)tag.Year
                    : null;

                return new TrackRecord
                {
                    FilePath = canonicalPath,
                    Title = title,
                    Artist = artist,
                    Album = album,
                    Year = year,
                    DurationMs = durationMs,
                    IsFavorite = false,
                    DateAdded = dateAddedUnixSeconds,
                    LastModifiedTicks = lastModifiedTicks
                };
            }
            catch (TagLib.UnsupportedFormatException)
            {
                // Some supported containers (e.g. raw .amr/.3gp/.alac) may lack TagLib tag parsers;
                // index with safe filename metadata if the file is readable and non-empty.
                return new TrackRecord
                {
                    FilePath = canonicalPath,
                    Title = fallbackTitle,
                    Artist = "Unknown Artist",
                    Album = "Unknown Album",
                    Year = null,
                    DurationMs = 0L,
                    IsFavorite = false,
                    DateAdded = dateAddedUnixSeconds,
                    LastModifiedTicks = lastModifiedTicks
                };
            }
            catch (TagLib.CorruptFileException)
            {
                return null;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? CleanTagValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string cleaned = value.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string? JoinCleanValues(string[]? values)
    {
        if (values is null || values.Length == 0)
        {
            return null;
        }

        var cleaned = values
            .Select(CleanTagValue)
            .Where(static s => !string.IsNullOrEmpty(s))
            .ToArray();

        return cleaned.Length == 0 ? null : string.Join(", ", cleaned);
    }
}
