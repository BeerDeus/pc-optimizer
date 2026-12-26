using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Core.Safety;

public enum CleanupScope
{
    /// <summary>Uniquement ce qui est à l'intérieur ; le dossier lui-même est conservé.</summary>
    ContentsOnly,

    /// <summary>Uniquement un fichier dont le nom correspond au dernier motif.</summary>
    MatchingFile,

    /// <summary>Le dossier et tout son contenu.</summary>
    FolderAndContents,
}

/// <summary>
/// Motif de cible : un dossier de base réel, puis des segments où « * » remplace une partie d'UN seul segment.
/// </summary>
public sealed record CleanupTarget(string BaseDirectory, IReadOnlyList<string> Segments, CleanupScope Scope)
{
    /// <summary>Noms toujours refusés, avec tout leur contenu, juste sous le dossier visé.</summary>
    public IReadOnlySet<string> ExcludedNames { get; init; } = new HashSet<string>();
}

/// <summary>
/// Seules exceptions à la liste noire. Codées en dur et couvertes par les tests : toute nouvelle cible
/// doit être ajoutée ici, avec un test, et nulle part ailleurs.
/// </summary>
public static class CleanupTargets
{
    /// <summary>Âge minimal d'un fichier temporaire, comme le Nettoyage de disque de Windows.</summary>
    public static TimeSpan TempMinimumAge { get; } = TimeSpan.FromDays(7);

    /// <summary>
    /// « .net » : DLL extraites par les programmes .NET à fichier unique, dont PC Optimizer. Elles gardent de vieilles
    /// dates et servent à chaque lancement.
    /// </summary>
    private static readonly HashSet<string> ReservedTempNames = new(StringComparer.OrdinalIgnoreCase) { ".net" };

    /// <summary>Navigateurs Chromium, relatifs à %LocalAppData%, avec leur nom et leur processus.</summary>
    public static IReadOnlyList<BrowserDefinition> ChromiumBrowsers { get; } =
    [
        new("Google Chrome", "chrome", @"Google\Chrome\User Data"),
        new("Microsoft Edge", "msedge", @"Microsoft\Edge\User Data"),
        new("Brave", "brave", @"BraveSoftware\Brave-Browser\User Data"),
        new("Vivaldi", "vivaldi", @"Vivaldi\User Data"),
        new("Chromium", "chrome", @"Chromium\User Data"),
    ];

    public static BrowserDefinition Opera { get; } = new("Opera", "opera", @"Opera Software\Opera Stable");

    public static BrowserDefinition OperaGx { get; } = new("Opera GX", "opera", @"Opera Software\Opera GX Stable");

    public static BrowserDefinition Firefox { get; } = new("Mozilla Firefox", "firefox", @"Mozilla\Firefox\Profiles");

    private static readonly string[] ProfileCaches = ["Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache"];
    private static readonly string[] SharedCaches = ["ShaderCache", "GrShaderCache", "GraphiteDawnCache"];
    private static readonly string[] FirefoxCaches = ["cache2", "startupCache"];

    /// <summary>
    /// Noms qui contiennent ou côtoient des données personnelles de navigateur. Refusés à n'importe quel niveau
    /// d'une cible « navigateur », même si un motif venait à les couvrir par erreur.
    /// </summary>
    public static IReadOnlySet<string> ProtectedBrowserNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Login Data", "Login Data For Account", "Cookies", "Cookies-journal", "Network", "History", "Web Data",
        "Bookmarks", "Bookmarks.bak", "Preferences", "Secure Preferences", "Local State", "Local Storage",
        "Session Storage", "Sessions", "Current Session", "Current Tabs", "Last Session", "Last Tabs", "IndexedDB",
        "Extensions", "Extension State", "Local Extension Settings", "Sync Extension Settings", "Sync Data",
        "Favicons", "Top Sites", "Service Worker", "File System", "databases", "Accounts", "AutofillStrikeDatabase",
        "logins.json", "logins-backup.json", "key3.db", "key4.db", "cert9.db", "cookies.sqlite", "places.sqlite",
        "favicons.sqlite", "formhistory.sqlite", "permissions.sqlite", "sessionstore.jsonlz4", "sessionstore-backups",
        "bookmarkbackups", "storage", "prefs.js", "extensions.json", "handlers.json", "signedInUser.json",
    };

    public static IReadOnlyList<CleanupTarget> For(CleanupCategoryId category, SystemLocations locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        return category switch
        {
            CleanupCategoryId.UserTemp => [new(locations.LocalAppData, ["Temp"], CleanupScope.ContentsOnly) { ExcludedNames = ReservedTempNames }],
            CleanupCategoryId.WindowsTemp => [new(locations.WindowsDirectory, ["Temp"], CleanupScope.ContentsOnly) { ExcludedNames = ReservedTempNames }],
            CleanupCategoryId.BrowserCache => [.. BrowserTargets(locations.LocalAppData).Select(t => t.Target)],
            CleanupCategoryId.Thumbnails =>
            [
                new(locations.LocalAppData, ["Microsoft", "Windows", "Explorer", "thumbcache_*.db"], CleanupScope.MatchingFile),
                new(locations.LocalAppData, ["Microsoft", "Windows", "Explorer", "iconcache_*.db"], CleanupScope.MatchingFile),
            ],
            CleanupCategoryId.WindowsUpdateCache =>
                [new(locations.WindowsDirectory, ["SoftwareDistribution", "Download"], CleanupScope.ContentsOnly)],
            CleanupCategoryId.WindowsOld =>
                [new(locations.SystemDrive, ["Windows.old"], CleanupScope.FolderAndContents)],

            // Corbeille et magasin de composants passent par les API Windows, jamais par des chemins.
            CleanupCategoryId.RecycleBin or CleanupCategoryId.ComponentStore => [],
            _ => [],
        };
    }

    public static IEnumerable<(BrowserDefinition Browser, CleanupTarget Target)> BrowserTargets(string localAppData)
    {
        foreach (var browser in ChromiumBrowsers)
        {
            var userData = localAppData + '\\' + browser.RelativeDirectory;
            foreach (var cache in ProfileCaches)
            {
                yield return (browser, new(userData, ["*", cache], CleanupScope.ContentsOnly));
            }

            foreach (var cache in SharedCaches)
            {
                yield return (browser, new(userData, [cache], CleanupScope.ContentsOnly));
            }
        }

        foreach (var opera in new[] { Opera, OperaGx })
        {
            var root = localAppData + '\\' + opera.RelativeDirectory;
            foreach (var cache in ProfileCaches)
            {
                yield return (opera, new(root, [cache], CleanupScope.ContentsOnly));
                yield return (opera, new(root, ["*", cache], CleanupScope.ContentsOnly));
            }
        }

        foreach (var cache in FirefoxCaches)
        {
            yield return (Firefox, new(localAppData + '\\' + Firefox.RelativeDirectory, ["*", cache], CleanupScope.ContentsOnly));
        }
    }

    /// <summary>Vrai si le chemin NORMALISÉ correspond à la cible.</summary>
    public static bool Matches(CleanupTarget target, string path) =>
        MatchesPattern(target, path, out var isExcluded) && !isExcluded;

    /// <summary>Vrai si le chemin est dans une cible mais conservé d'office : il n'y a alors rien à signaler.</summary>
    public static bool IsExcluded(CleanupCategoryId category, SystemLocations locations, string path) =>
        For(category, locations).Any(t => t.ExcludedNames.Count > 0 && MatchesPattern(t, path, out var isExcluded) && isExcluded);

    private static bool MatchesPattern(CleanupTarget target, string path, out bool isExcluded)
    {
        ArgumentNullException.ThrowIfNull(target);
        isExcluded = false;
        if (!WindowsPath.TryNormalize(target.BaseDirectory, out var root) || !WindowsPath.IsStrictlyUnder(path, root))
        {
            return false;
        }

        var rest = path[(root.EndsWith('\\') ? root.Length : root.Length + 1)..].Split('\\');
        var count = target.Segments.Count;
        var lengthMatches = target.Scope switch
        {
            CleanupScope.ContentsOnly => rest.Length > count,
            CleanupScope.MatchingFile => rest.Length == count,
            CleanupScope.FolderAndContents => rest.Length >= count,
            _ => false,
        };

        if (!lengthMatches)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            if (!SegmentMatches(target.Segments[i], rest[i]))
            {
                return false;
            }
        }

        isExcluded = rest.Length > count && target.ExcludedNames.Contains(rest[count]);
        return true;
    }

    public static bool SegmentMatches(string pattern, string segment)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(segment);
        var star = pattern.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
        {
            return string.Equals(pattern, segment, WindowsPath.Comparison);
        }

        var prefix = pattern[..star];
        var suffix = pattern[(star + 1)..];
        return segment.Length >= prefix.Length + suffix.Length
            && segment.StartsWith(prefix, WindowsPath.Comparison)
            && segment.EndsWith(suffix, WindowsPath.Comparison);
    }
}

/// <param name="Name">Nom affiché.</param>
/// <param name="ProcessName">Processus qui ne doit pas être ouvert pendant le nettoyage.</param>
/// <param name="RelativeDirectory">Dossier relatif à %LocalAppData%.</param>
public sealed record BrowserDefinition(string Name, string ProcessName, string RelativeDirectory);
