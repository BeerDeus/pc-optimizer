using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Cleaning;

/// <summary>
/// Supprime un dossier de travail que nous venons de créer dans C:\Windows\Temp. Même mécanique que le nettoyage :
/// par handle, chemin final contrôlé, liens retirés sans être suivis.
/// </summary>
public sealed class ScratchFolderCleaner(ICleanupFileSystem files, IPathGuard guard)
{
    /// <returns>Vrai si le dossier n'existe plus.</returns>
    public bool TryDelete(string root)
    {
        if (!WindowsPath.TryNormalize(root, out var normalized))
        {
            return false;
        }

        var isEmpty = true;
        var folders = new List<string>();
        var pending = new Stack<string>();
        pending.Push(normalized);
        while (pending.TryPop(out var folder))
        {
            folders.Add(folder);
            foreach (var entry in List(folder))
            {
                var path = folder + '\\' + entry.Name;
                if (entry is { IsDirectory: true, IsLink: false, IsUnidentified: false })
                {
                    pending.Push(path);
                }
                else
                {
                    isEmpty &= TryDeleteItem(path, entry.IsDirectory || entry.IsLink);
                }
            }
        }

        // Du plus profond au moins profond : un sous-dossier est toujours découvert après son parent.
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            isEmpty &= TryDeleteItem(folders[i], isFolderOrLink: true);
        }

        return isEmpty;
    }

    private IReadOnlyList<CleanupEntry> List(string folder)
    {
        try
        {
            var listed = files.List(folder);
            return IsExpected(listed.FinalPath, folder) ? listed.Entries : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // La suppression du dossier échouera à son tour, et c'est elle qui rend compte.
            return [];
        }
    }

    private bool TryDeleteItem(string path, bool isFolderOrLink)
    {
        try
        {
            using var handle = files.Open(path, isFolderOrLink ? CleanupAccess.DeleteFolderOrLink : CleanupAccess.DeleteFile);
            if (!IsExpected(handle.FinalPath, path))
            {
                return false;
            }

            handle.Delete();
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool IsExpected(string finalPath, string path) =>
        WindowsPath.TryNormalize(finalPath, out var final) && WindowsPath.AreEqual(final, path)
        && guard.CheckCleanupHandlePath(CleanupCategoryId.WindowsTemp, finalPath).IsAllowed;
}
