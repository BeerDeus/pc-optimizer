using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>
/// Services de synchronisation autres que OneDrive, reconnus à un nom de dossier ou aux fichiers qu'ils laissent. Simple
/// indice : son absence ne prouve rien, d'où le rappel général avant de supprimer les originaux.
/// </summary>
internal static class SyncFolders
{
    private static readonly string[] Names =
    [
        "Dropbox", "Google Drive", "Mon Drive", "My Drive", "iCloudDrive", "iCloud Drive", "Box Sync", "pCloud Sync", "pCloudDrive",
        "Nextcloud", "ownCloud", "MEGA", "MEGAsync", "Proton Drive", "SynologyDrive", "kDrive",
    ];

    private static readonly string[] Markers =
    [
        ".dropbox", ".dropbox.cache", ".tmp.drivedownload", ".tmp.driveupload", ".nextcloudsync.log", ".owncloudsync.log", ".sync_exclude.lst",
    ];

    /// <summary>Dossier synchronisé contenant ce chemin, ou <c>null</c>.</summary>
    public static string? Find(IMoveFileSystem files, string path)
    {
        for (var folder = path; !WindowsPath.IsRoot(folder); folder = MoveNames.Parent(folder))
        {
            var name = MoveNames.Leaf(folder);
            if (Array.Exists(Names, n => string.Equals(n, name, WindowsPath.Comparison))
                || name.StartsWith("Dropbox (", WindowsPath.Comparison) || name.StartsWith("Dropbox - ", WindowsPath.Comparison)
                || Array.Exists(Markers, m => Exists(files, MoveNames.Join(folder, m))))
            {
                return folder;
            }
        }

        return null;
    }

    private static bool Exists(IMoveFileSystem files, string path)
    {
        try
        {
            return files.Find(path) is not null;
        }
        catch (MoveIOException)
        {
            // Dossier parent illisible : pas d'indice, donc pas d'avertissement particulier.
            return false;
        }
    }
}
