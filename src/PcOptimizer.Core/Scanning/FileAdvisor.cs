using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Scanning;

/// <param name="IsSystemItem">Appartient à Windows : jamais proposé, masquable dans les listes.</param>
/// <param name="Text">Conseil court affichable, ou <c>null</c> s'il n'y a rien à signaler.</param>
public sealed record FileAdvice(bool IsSystemItem, string? Text)
{
    public static FileAdvice None { get; } = new(false, null);
}

/// <summary>
/// Dit à qui appartient un élément trouvé par l'analyse. Purement informatif : l'autorisation d'agir reste
/// l'affaire de <see cref="PathGuard"/>.
/// </summary>
public sealed class FileAdvisor
{
    private static readonly FileAdvice Hibernation = new(true, "Fichier de mise en veille prolongée : voir Nettoyage");
    private static readonly FileAdvice VirtualMemory = new(true, "Mémoire virtuelle de Windows : à ne pas toucher");
    private static readonly FileAdvice RecycleBin = new(true, "Corbeille : voir Nettoyage");
    private static readonly FileAdvice OldWindows = new(true, "Ancienne version de Windows : voir Nettoyage");
    private static readonly FileAdvice RestorePoints = new(true, "Points de restauration de Windows : à ne pas toucher");
    private static readonly FileAdvice Components = new(true, "Composants de Windows : voir Nettoyage, ne rien supprimer à la main");
    private static readonly FileAdvice UpdateCache = new(true, "Téléchargements de Windows Update : voir Nettoyage");
    private static readonly FileAdvice Installers = new(true, "Sert à réparer ou désinstaller vos programmes : à ne pas toucher");
    private static readonly FileAdvice WindowsFile = new(true, "Fichier de Windows : à ne pas toucher");
    private static readonly FileAdvice WindowsFolder = new(true, "Dossier de Windows : à ne pas toucher");
    private static readonly FileAdvice SessionFile = new(true, "Réglages de votre session Windows : à ne pas toucher");
    private static readonly FileAdvice Temporary = new(false, "Fichiers temporaires : voir Nettoyage");
    private static readonly FileAdvice Program = new(false, "Programmes installés : à désinstaller depuis les Paramètres de Windows");
    private static readonly FileAdvice ProgramData = new(false, "Données de vos programmes : ne rien supprimer à la main");
    private static readonly FileAdvice Own = new(false, "Fichier de PC Optimizer");
    private static readonly FileAdvice OtherSession = new(false, "Appartient à une autre session de ce PC");

    private readonly string[] _programFolders;
    private readonly string _windows;
    private readonly string _users;
    private readonly string _profile;
    private readonly string _programData;
    private readonly string _localAppData;
    private readonly string _roamingAppData;
    private readonly string _ownData;
    private readonly string? _executable;

    public FileAdvisor(ISystemLocationsProvider locations)
    {
        ArgumentNullException.ThrowIfNull(locations);
        var known = locations.Get();
        _windows = Normalize(known.WindowsDirectory);
        _users = Normalize(known.UsersDirectory);
        _profile = Normalize(known.UserProfile);
        _programData = Normalize(known.ProgramData);
        _localAppData = Normalize(known.LocalAppData);
        _roamingAppData = Normalize(known.RoamingAppData);
        _ownData = Normalize(known.AppDataDirectory);
        _executable = known.ExecutablePath is { } executable ? Normalize(executable) : null;
        _programFolders = [.. known.ProgramFilesDirectories.Select(Normalize)];
    }

    public FileAdvice Advise(string path, bool isFolder = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var normalized = Normalize(path);
        if (normalized.Length <= 3 || normalized[1] != ':')
        {
            return FileAdvice.None;
        }

        var segments = WindowsPath.Segments(normalized);
        return AdviseRoot(normalized, segments, isFolder)
            ?? AdviseSystemFile(segments[^1], isFolder)
            ?? AdviseUser(normalized, segments)
            ?? FileAdvice.None;
    }

    /// <summary>
    /// Éléments où les doublons sont normaux (Windows, programmes installés et leurs données) : les comparer serait
    /// long, inutile et tentant à supprimer.
    /// </summary>
    public bool IsExcludedFromDuplicates(string path)
    {
        var advice = Advise(path);
        return advice.IsSystemItem || ReferenceEquals(advice, Program) || ReferenceEquals(advice, ProgramData)
            || ReferenceEquals(advice, Temporary) || ReferenceEquals(advice, Own) || ReferenceEquals(advice, OtherSession);
    }

    private FileAdvice? AdviseRoot(string path, string[] segments, bool isFolder)
    {
        var first = segments[0];
        if (Is(first, "$Recycle.Bin"))
        {
            return RecycleBin;
        }

        if (Is(first, "System Volume Information"))
        {
            return RestorePoints;
        }

        if (first.StartsWith("Windows.old", WindowsPath.Comparison))
        {
            return OldWindows;
        }

        if (WindowsPath.IsSameOrUnder(path, _windows))
        {
            return AdviseWindows(path, isFolder);
        }

        if (Array.Exists(_programFolders, f => WindowsPath.IsSameOrUnder(path, f))
            || Is(first, "Program Files") || Is(first, "Program Files (x86)") || Is(first, "Program Files (Arm)")
            || Is(first, "WindowsApps"))
        {
            return Program;
        }

        if (WindowsPath.IsSameOrUnder(path, _programData) || Is(first, "ProgramData"))
        {
            return ProgramData;
        }

        return PathGuard.ProtectedRootFolders.Contains(first) || first.StartsWith('$')
            ? isFolder ? WindowsFolder : WindowsFile
            : null;
    }

    private FileAdvice AdviseWindows(string path, bool isFolder)
    {
        if (WindowsPath.IsSameOrUnder(path, _windows + @"\WinSxS"))
        {
            return Components;
        }

        if (WindowsPath.IsSameOrUnder(path, _windows + @"\SoftwareDistribution\Download"))
        {
            return UpdateCache;
        }

        if (WindowsPath.IsSameOrUnder(path, _windows + @"\Installer"))
        {
            return Installers;
        }

        return isFolder ? WindowsFolder : WindowsFile;
    }

    private static FileAdvice? AdviseSystemFile(string name, bool isFolder)
    {
        if (isFolder || !PathGuard.ProtectedFiles.Contains(name))
        {
            return null;
        }

        if (Is(name, "hiberfil.sys"))
        {
            return Hibernation;
        }

        return Is(name, "pagefile.sys") || Is(name, "swapfile.sys") ? VirtualMemory : WindowsFile;
    }

    private FileAdvice? AdviseUser(string path, string[] segments)
    {
        if (WindowsPath.IsSameOrUnder(path, _ownData)
            || (_executable is not null && WindowsPath.AreEqual(path, _executable)))
        {
            return Own;
        }

        if (WindowsPath.IsSameOrUnder(path, _localAppData + @"\Temp"))
        {
            return Temporary;
        }

        if (WindowsPath.IsSameOrUnder(path, _localAppData)
            || WindowsPath.IsSameOrUnder(path, _roamingAppData)
            || WindowsPath.IsSameOrUnder(path, _profile + @"\AppData"))
        {
            return ProgramData;
        }

        if (WindowsPath.IsStrictlyUnder(path, _profile))
        {
            return segments[WindowsPath.Segments(_profile).Length].StartsWith("NTUSER", WindowsPath.Comparison) ? SessionFile : null;
        }

        if (!WindowsPath.IsStrictlyUnder(path, _users) || WindowsPath.AreEqual(path, _profile))
        {
            return null;
        }

        return Is(segments[WindowsPath.Segments(_users).Length], "Public") ? null : OtherSession;
    }

    private static bool Is(string left, string right) => WindowsPath.AreEqual(left, right);

    /// <summary>
    /// L'analyse peut rencontrer des noms que <see cref="WindowsPath"/> refuse (point final, nom réservé) :
    /// ils restent comparables tels quels, car aucune action n'en dépend.
    /// </summary>
    private static string Normalize(string path) =>
        WindowsPath.TryNormalize(path, out var normalized) ? normalized : path.Replace('/', '\\').TrimEnd('\\');
}
