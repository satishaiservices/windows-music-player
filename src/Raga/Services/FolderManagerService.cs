using System.IO;
using Microsoft.Win32;
using Raga.Models;

namespace Raga.Services;

public interface IFolderPicker
{
    string? PickFolder(string title, string? initialDirectory = null);
}

public sealed class WindowsOpenFolderPicker : IFolderPicker
{
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}

public sealed class FolderManagerService
{
    private readonly LibraryDatabase _database;
    private readonly IFolderPicker _folderPicker;

    public FolderManagerService(LibraryDatabase database, IFolderPicker? folderPicker = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _folderPicker = folderPicker ?? new WindowsOpenFolderPicker();
    }

    public Task EnsureDefaultFolderSeededAsync(string? defaultFolderOverride = null, CancellationToken cancellationToken = default)
        => _database.SeedDefaultWatchedFolderOnFirstLaunchAsync(defaultFolderOverride, cancellationToken);

    public Task<IReadOnlyList<WatchedFolder>> GetWatchedFoldersAsync(CancellationToken cancellationToken = default)
        => _database.GetWatchedFoldersAsync(cancellationToken);

    public async Task<WatchedFolder?> AddFolderInteractiveAsync(CancellationToken cancellationToken = default)
    {
        string? initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string? selectedPath = _folderPicker.PickFolder("Select Music Folder or Drive", initialDir);
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return null;
        }

        return await AddFolderAsync(selectedPath, isDefault: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WatchedFolder> AddFolderAsync(
        string folderPath,
        bool isDefault = false,
        CancellationToken cancellationToken = default)
    {
        if (!AppPaths.TryNormalizeFolderPath(folderPath, out string canonicalPath))
        {
            throw new ArgumentException("The selected folder path is invalid.", nameof(folderPath));
        }

        if (!Directory.Exists(canonicalPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: {canonicalPath}");
        }

        return await _database.AddWatchedFolderAsync(canonicalPath, isDefault, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> RemoveFolderAsync(long folderId, CancellationToken cancellationToken = default)
        => _database.RemoveWatchedFolderAsync(folderId, cancellationToken);
}
