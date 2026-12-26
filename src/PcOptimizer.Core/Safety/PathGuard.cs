using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Core.Safety;

/// <summary>
/// Liste noire codée en dur. Chaque contrôle porte sur le chemin demandé ET sur le chemin réel une fois
/// les junctions, liens symboliques et noms courts résolus. Tout échec de résolution vaut refus.
/// </summary>
public sealed class PathGuard : IPathGuard
{
    /// <summary>Dossiers protégés à la racine de N'IMPORTE QUEL disque (autre Windows installé compris).</summary>
    public static IReadOnlySet<string> ProtectedRootFolders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Windows.old.000", "Program Files", "Program Files (x86)", "Program Files (Arm)", "ProgramData",
        "System Volume Information", "Recovery", "Boot", "EFI", "PerfLogs", "MSOCache", "Config.Msi",
        "WindowsApps", "WpSystem", "WUDownloadCache", "Documents and Settings", "ESD", "System Repair",
        "Windows10Upgrade", "found.000",
    };

    /// <summary>Fichiers protégés où qu'ils soient.</summary>
    public static IReadOnlySet<string> ProtectedFiles { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "swapfile.sys", "hiberfil.sys", "bootmgr", "bootmgr.efi", "BOOTNXT", "BOOTSECT.BAK", "bootstat.dat",
        "DumpStack.log", "DumpStack.log.tmp", "ntldr", "NTDETECT.COM", "boot.ini", "winre.wim",
    };

    private readonly IPathResolver _resolver;
    private readonly SystemLocations _locations;
    private readonly List<string> _systemFolders = [];
    private readonly List<string> _appDataFolders = [];
    private readonly List<string> _ownPaths = [];
    private readonly List<string> _usersDirectories = [];
    private readonly List<string> _userProfiles = [];

    public PathGuard(ISystemLocationsProvider locations, IPathResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
        _locations = locations.Get();

        AddBoth(_systemFolders, _locations.WindowsDirectory);
        AddBoth(_systemFolders, _locations.ProgramData);
        foreach (var folder in _locations.ProgramFilesDirectories)
        {
            AddBoth(_systemFolders, folder);
        }

        AddBoth(_appDataFolders, _locations.LocalAppData);
        AddBoth(_appDataFolders, _locations.RoamingAppData);
        AddBoth(_appDataFolders, _locations.UserProfile + @"\AppData");
        AddBoth(_ownPaths, _locations.AppDataDirectory);
        if (_locations.ExecutablePath is { } executable)
        {
            AddBoth(_ownPaths, executable);
        }

        AddBoth(_usersDirectories, _locations.UsersDirectory);
        AddBoth(_userProfiles, _locations.UserProfile);
    }

    public GuardVerdict CheckMoveSource(string path) => CheckBoth(path, CheckSource);

    public GuardVerdict CheckMoveDestination(string path) => CheckBoth(path, CheckDestination);

    public GuardVerdict CheckCleanup(CleanupCategoryId category, string path) =>
        CheckBoth(path, p => CheckTarget(category, p));

    public GuardVerdict CheckCleanupHandlePath(CleanupCategoryId category, string finalPath) =>
        WindowsPath.TryNormalize(finalPath, out var normalized) ? CheckTarget(category, normalized) : Invalid();

    private GuardVerdict CheckBoth(string path, Func<string, GuardVerdict> check)
    {
        if (!WindowsPath.TryNormalize(path, out var normalized))
        {
            return Invalid();
        }

        var lexical = check(normalized);
        if (!lexical.IsAllowed)
        {
            return lexical;
        }

        if (!WindowsPath.TryNormalize(_resolver.Resolve(normalized), out var real))
        {
            return new(GuardReason.UnresolvablePath, "L'emplacement réel n'a pas pu être vérifié. Par sécurité, l'action est refusée.");
        }

        return check(real);
    }

    private GuardVerdict CheckSource(string path)
    {
        var common = CheckProtected(path);
        if (!common.IsAllowed)
        {
            return common;
        }

        if (ContainsAny(path, _systemFolders) || ContainsAny(path, _appDataFolders)
            || ContainsAny(path, _usersDirectories) || ContainsAny(path, _userProfiles))
        {
            return new(GuardReason.ContainsProtectedFolder, "Ce dossier contient des éléments indispensables à Windows ou à vos programmes.");
        }

        return ContainsAny(path, _ownPaths)
            ? new(GuardReason.OwnFiles, "Ce dossier contient PC Optimizer lui-même.")
            : GuardVerdict.Allow;
    }

    private GuardVerdict CheckDestination(string path) => CheckProtected(path);

    private GuardVerdict CheckProtected(string path)
    {
        if (WindowsPath.IsRoot(path))
        {
            return new(GuardReason.DriveRoot, "La racine d'un disque ne peut pas être utilisée ici.");
        }

        var segments = WindowsPath.Segments(path);
        if (segments[0].StartsWith('$') || ProtectedRootFolders.Contains(segments[0])
            || _systemFolders.Exists(f => WindowsPath.IsSameOrUnder(path, f)))
        {
            return new(GuardReason.SystemFolder, "Ce dossier appartient à Windows ou à un programme installé : il ne doit pas être modifié.");
        }

        // À n'importe quel niveau : « WindowsApps » abrite les applications du Store, avec des droits particuliers.
        if (Array.Exists(segments, s => string.Equals(s, "WindowsApps", WindowsPath.Comparison)))
        {
            return new(GuardReason.SystemFolder, "Ce dossier contient des applications du Microsoft Store.");
        }

        if (ProtectedFiles.Contains(segments[^1]))
        {
            return new(GuardReason.ProtectedFile, "Ce fichier est nécessaire au fonctionnement de Windows.");
        }

        if (_appDataFolders.Exists(f => WindowsPath.IsSameOrUnder(path, f)))
        {
            return AppData();
        }

        if (_ownPaths.Exists(f => WindowsPath.IsSameOrUnder(path, f)))
        {
            return new(GuardReason.OwnFiles, "Ce fichier appartient à PC Optimizer.");
        }

        return CheckUsers(path);
    }

    private GuardVerdict CheckUsers(string path)
    {
        if (_userProfiles.Find(p => WindowsPath.IsStrictlyUnder(path, p)) is { } profile)
        {
            var name = WindowsPath.Segments(path)[WindowsPath.Segments(profile).Length];
            return string.Equals(name, "AppData", WindowsPath.Comparison) ? AppData()
                : name.StartsWith("NTUSER", WindowsPath.Comparison)
                    ? new(GuardReason.ProtectedFile, "Ce fichier contient les réglages de votre session Windows.")
                : GuardVerdict.Allow;
        }

        if (_userProfiles.Exists(p => WindowsPath.AreEqual(path, p)))
        {
            return new(GuardReason.ContainsProtectedFolder, "Votre dossier personnel entier ne peut pas être déplacé. Choisissez un dossier précis.");
        }

        // Un dossier « Users » existe aussi sur un éventuel second Windows : même protection sur tous les disques.
        var segments = WindowsPath.Segments(path);
        string[] inside;
        if (_usersDirectories.Find(u => WindowsPath.IsSameOrUnder(path, u)) is { } users)
        {
            inside = segments[WindowsPath.Segments(users).Length..];
        }
        else if (string.Equals(segments[0], "Users", WindowsPath.Comparison))
        {
            inside = segments[1..];
        }
        else
        {
            return GuardVerdict.Allow;
        }

        if (inside.Length >= 2 && string.Equals(inside[1], "AppData", WindowsPath.Comparison))
        {
            return AppData();
        }

        var isPublicContent = inside.Length >= 3 && string.Equals(inside[0], "Public", WindowsPath.Comparison);
        return isPublicContent
            ? GuardVerdict.Allow
            : new(GuardReason.OtherUserProfile, "Ce dossier appartient à une autre session ou est partagé par toutes les sessions.");
    }

    private GuardVerdict CheckTarget(CleanupCategoryId category, string path)
    {
        if (category == CleanupCategoryId.BrowserCache
            && Array.Exists(WindowsPath.Segments(path), CleanupTargets.ProtectedBrowserNames.Contains))
        {
            return new(GuardReason.ProtectedFile, "Donnée personnelle du navigateur : jamais supprimée.");
        }

        return CleanupTargets.For(category, _locations).Any(t => CleanupTargets.Matches(t, path))
            ? GuardVerdict.Allow
            : new(GuardReason.NotACleanupTarget, "Cet élément ne fait pas partie des cibles de nettoyage autorisées.");
    }

    private static GuardVerdict Invalid() => new(GuardReason.InvalidPath, "Ce chemin n'est pas pris en charge.");

    private static GuardVerdict AppData() =>
        new(GuardReason.AppData, "Ce dossier contient les données et réglages de vos programmes : il ne doit pas être modifié.");

    private static bool ContainsAny(string path, List<string> protectedPaths) =>
        protectedPaths.Exists(p => WindowsPath.IsSameOrUnder(p, path));

    /// <summary>Ajoute l'emplacement déclaré et son emplacement réel s'il a été déporté par une junction.</summary>
    private void AddBoth(List<string> list, string path)
    {
        list.Add(Require(path));
        if (WindowsPath.TryNormalize(_resolver.Resolve(path), out var real) && !list.Contains(real, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(real);
        }
    }

    /// <summary>Sans emplacements système fiables, aucun contrôle n'a de sens : on refuse de démarrer.</summary>
    private static string Require(string path) =>
        WindowsPath.TryNormalize(path, out var normalized) && !WindowsPath.IsRoot(normalized)
            ? normalized
            : throw new InvalidOperationException("Emplacement système illisible.");
}
