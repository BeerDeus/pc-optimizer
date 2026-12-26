using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Core.Safety;

/// <summary>Emplacements système réels de la machine, lus via l'API Windows et non devinés.</summary>
public sealed record SystemLocations
{
    /// <summary>« C:\ ».</summary>
    public required string SystemDrive { get; init; }

    public required string WindowsDirectory { get; init; }

    public required IReadOnlyList<string> ProgramFilesDirectories { get; init; }

    public required string ProgramData { get; init; }

    /// <summary>« C:\Users ».</summary>
    public required string UsersDirectory { get; init; }

    public required string UserProfile { get; init; }

    public required string LocalAppData { get; init; }

    public required string RoamingAppData { get; init; }

    /// <summary>Dossier où l'application range journaux, historique et réglages.</summary>
    public required string AppDataDirectory { get; init; }

    /// <summary>Chemin du .exe en cours, pour ne jamais se déplacer soi-même.</summary>
    public string? ExecutablePath { get; init; }
}

public interface ISystemLocationsProvider
{
    SystemLocations Get();
}

public interface IPathResolver
{
    /// <summary>
    /// Chemin réel après résolution de tous les liens et noms courts 8.3 ; pour un élément inexistant,
    /// résout le parent existant le plus proche et ajoute la suite. <c>null</c> si la résolution échoue :
    /// l'appelant DOIT alors refuser.
    /// </summary>
    string? Resolve(string path);
}

public enum GuardReason
{
    Allowed,
    InvalidPath,
    UnresolvablePath,
    DriveRoot,
    SystemFolder,
    ProtectedFile,
    AppData,
    ContainsProtectedFolder,
    OtherUserProfile,
    OwnFiles,
    NotACleanupTarget,
}

public sealed record GuardVerdict(GuardReason Reason, string Message)
{
    public bool IsAllowed => Reason == GuardReason.Allowed;

    public static GuardVerdict Allow { get; } = new(GuardReason.Allowed, string.Empty);
}

/// <summary>Dernier rempart avant toute écriture ou suppression. Dans le doute, la réponse est non.</summary>
public interface IPathGuard
{
    GuardVerdict CheckMoveSource(string path);

    GuardVerdict CheckMoveDestination(string path);

    /// <summary>
    /// Contrôle de planification : n'accepte que les éléments situés dans une cible précise de la catégorie,
    /// avant ET après résolution des liens.
    /// </summary>
    GuardVerdict CheckCleanup(CleanupCategoryId category, string path);

    /// <summary>
    /// Contrôle final, obligatoire juste avant une suppression. <paramref name="finalPath"/> doit provenir de
    /// GetFinalPathNameByHandle sur le handle qui sert ENSUITE à supprimer : rien ne peut être échangé entre
    /// le contrôle et l'action.
    /// </summary>
    GuardVerdict CheckCleanupHandlePath(CleanupCategoryId category, string finalPath);
}
