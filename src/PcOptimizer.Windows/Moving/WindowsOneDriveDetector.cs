using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Windows.Moving;

/// <summary>
/// Dossiers OneDrive déclarés par le client (comptes personnels et professionnels). Complète la détection fichier par
/// fichier de <see cref="WindowsMoveFileSystem"/>, car Windows cache la balise OneDrive d'un fichier déjà téléchargé.
/// </summary>
public sealed class WindowsOneDriveDetector : IOneDriveDetector
{
    private const string Key = @"Software\Microsoft\OneDrive";

    private readonly IPathResolver _resolver;
    private readonly Func<IEnumerable<string>> _roots;

    public WindowsOneDriveDetector(IPathResolver resolver)
        : this(resolver, ReadRoots)
    {
    }

    internal WindowsOneDriveDetector(IPathResolver resolver, Func<IEnumerable<string>> roots)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
        _roots = roots;
    }

    public string? FindOneDriveRoot(string path)
    {
        if (!WindowsPath.TryNormalize(path, out var normalized))
        {
            return null;
        }

        foreach (var root in _roots())
        {
            if (WindowsPath.TryNormalize(root, out var declared)
                && (WindowsPath.IsSameOrUnder(normalized, declared)
                    || (WindowsPath.TryNormalize(_resolver.Resolve(declared), out var real) && WindowsPath.IsSameOrUnder(normalized, real))))
            {
                return declared;
            }
        }

        return null;
    }

    private static List<string> ReadRoots()
    {
        var roots = new List<string>();
        try
        {
            using var oneDrive = Registry.CurrentUser.OpenSubKey(Key);
            Add(oneDrive);
            using var accounts = oneDrive?.OpenSubKey("Accounts");
            foreach (var name in accounts?.GetSubKeyNames() ?? [])
            {
                using var account = accounts!.OpenSubKey(name);
                Add(account);
            }
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Registre illisible : les attributs de chaque fichier restent contrôlés un par un.
        }

        return roots;

        void Add(RegistryKey? key)
        {
            if (key?.GetValue("UserFolder") is string { Length: > 0 } folder)
            {
                roots.Add(folder);
            }
        }
    }
}
