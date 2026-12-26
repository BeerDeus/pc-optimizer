using System.Diagnostics;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Windows.Startup;

/// <summary>
/// État d'un fichier ou dossier, sans jamais contacter le réseau ni déclencher de téléchargement OneDrive.
/// </summary>
/// <param name="Exists"><c>null</c> si non vérifiable : réseau, disque amovible, accès refusé, chemin ambigu.</param>
/// <param name="IsOnlineOnly">Vrai si l'ouvrir le téléchargerait.</param>
internal readonly record struct LocalFile(bool? Exists, bool IsDirectory, bool IsOnlineOnly)
{
    private const int MaxLinks = 16;

    /// <summary>FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN et RECALL_ON_DATA_ACCESS.</summary>
    private const FileAttributes OnlineOnly = (FileAttributes)(0x1000 | 0x4_0000 | 0x40_0000);

    private static readonly LocalFile Unknown = new(null, false, false);

    /// <summary>Vrai, faux ou inconnu, pour un fichier et non un dossier.</summary>
    public bool? IsFile => Exists == true ? !IsDirectory : Exists;

    public static LocalFile Inspect(string path) => Inspect(path, 0);

    /// <summary>Informations de version, ou <c>null</c> si le fichier ne peut pas être ouvert sans risque.</summary>
    public static FileVersionInfo? ReadVersion(string path)
    {
        if (Inspect(path) is not { Exists: true, IsDirectory: false, IsOnlineOnly: false })
        {
            return null;
        }

        try
        {
            return FileVersionInfo.GetVersionInfo(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Supprimé ou protégé entre-temps : éditeur inconnu.
            return null;
        }
    }

    /// <summary>
    /// Avance dossier par dossier : un lien local peut mener au réseau, et une simple question d'existence
    /// sur le chemin complet le suivrait.
    /// </summary>
    private static LocalFile Inspect(string path, int links)
    {
        if (links > MaxLinks || !WindowsPath.TryNormalize(path, out var normalized))
        {
            return Unknown;
        }

        var current = normalized[..3];
        try
        {
            // Lecture locale : le type d'un lecteur réseau est connu sans contacter le serveur.
            if (new DriveInfo(current).DriveType != DriveType.Fixed)
            {
                return Unknown;
            }

            var segments = WindowsPath.Segments(normalized);
            var attributes = FileAttributes.Directory;
            for (var i = 0; i < segments.Length; i++)
            {
                current = Path.Combine(current, segments[i]);
                attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) && new DirectoryInfo(current).LinkTarget is { } target)
                {
                    var destination = Path.GetFullPath(target, Path.GetDirectoryName(current)!);
                    return Inspect(Path.Combine([destination, .. segments[(i + 1)..]]), links + 1);
                }
            }

            return new LocalFile(true, attributes.HasFlag(FileAttributes.Directory), (attributes & OnlineOnly) != 0);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new LocalFile(false, false, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Accès refusé ou disque non prêt : on ne sait pas, et on le dit.
            return Unknown;
        }
    }
}
