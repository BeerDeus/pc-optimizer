using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Core.Moving;

public enum KnownFolderId
{
    Desktop,
    Documents,
    Downloads,
    Music,
    Pictures,
    Videos,
}

public sealed record KnownFolder
{
    public required KnownFolderId Id { get; init; }

    /// <summary>« Documents », « Images »…</summary>
    public required string DisplayName { get; init; }

    public required string CurrentPath { get; init; }

    public bool IsOnSystemDrive { get; init; }

    public bool IsOneDriveRedirected { get; init; }

    /// <summary>Explication si le déplacement est interdit, sinon <c>null</c>.</summary>
    public string? BlockedReason { get; init; }
}

public interface IKnownFolderService
{
    IReadOnlyList<KnownFolder> List();

    string GetPath(KnownFolderId id);

    /// <summary>
    /// SHSetKnownFolderPath : change l'emplacement enregistré, ne déplace aucun fichier. Physiquement écrit au retour, pour
    /// résister à une coupure de courant.
    /// </summary>
    void SetPath(KnownFolderId id, string path);
}

public interface IOneDriveDetector
{
    /// <summary>Racine OneDrive contenant ce chemin, ou <c>null</c>.</summary>
    string? FindOneDriveRoot(string path);
}

public enum GameLauncher
{
    Steam,
    Epic,
}

/// <summary>Jeu détecté. L'application ne le déplace jamais elle-même : elle guide vers la fonction du launcher.</summary>
public sealed record InstalledGame(GameLauncher Launcher, string Name, string InstallPath, long? SizeBytes, bool IsOnSystemDrive);

public interface IGameDetector
{
    Task<IReadOnlyList<InstalledGame>> DetectAsync(CancellationToken cancellationToken);
}

public enum TargetNoticeLevel
{
    Info,
    Warning,
    Blocking,
}

public sealed record TargetNotice(TargetNoticeLevel Level, string Message);

/// <summary>Disque cible possible, avec ses avertissements (HDD, même disque physique, amovible, santé, format).</summary>
public sealed record MoveTarget(VolumeInfo Volume, PhysicalDisk? Disk, IReadOnlyList<TargetNotice> Notices)
{
    public bool IsBlocked => Notices.Any(n => n.Level == TargetNoticeLevel.Blocking);
}

public enum MoveKind
{
    /// <summary>Dossier Windows (Documents, Images…) : l'emplacement officiel est mis à jour.</summary>
    KnownFolder,

    /// <summary>Fichier ou dossier choisi par l'utilisateur.</summary>
    UserItem,
}

public sealed record MoveRequest
{
    public required MoveKind Kind { get; init; }

    public KnownFolderId? KnownFolder { get; init; }

    public required string SourcePath { get; init; }

    /// <summary>Dossier d'accueil ; l'élément y est créé sous son nom, ou « nom (2) » si le nom est pris.</summary>
    public required string DestinationDirectory { get; init; }

    /// <summary>Dossiers seulement : laisser une junction à l'ancien emplacement pour les programmes qui l'utilisent.</summary>
    public bool LeaveLink { get; init; }
}

/// <summary>Fichier du manifeste. Les empreintes sont remplies après la copie.</summary>
public sealed record ManifestFile(string RelativePath, long Size, DateTime LastWriteUtc);

/// <summary>Résultat figé de la simulation d'un déplacement.</summary>
public sealed record MovePlan
{
    public required Guid JobId { get; init; }

    public required MoveRequest Request { get; init; }

    /// <summary>Chemin réel de la source, junctions résolues.</summary>
    public required string SourcePath { get; init; }

    /// <summary>Chemin final, garanti inexistant au moment de la simulation.</summary>
    public required string DestinationPath { get; init; }

    public required bool IsDirectory { get; init; }

    public required IReadOnlyList<ManifestFile> Files { get; init; }

    public required IReadOnlyList<string> Directories { get; init; }

    /// <summary>Liens trouvés dans la source : laissés sur place, signalés à l'utilisateur.</summary>
    public IReadOnlyList<string> SkippedLinks { get; init; } = [];

    public long TotalBytes { get; init; }

    public string? SourceVolumeSerial { get; init; }

    public string? DestinationVolumeSerial { get; init; }
}

public enum MoveStage
{
    Planned,
    Copying,

    /// <summary>Tous les SHA-256 concordent.</summary>
    Verified,

    /// <summary>Le dossier de copie temporaire a reçu son nom définitif.</summary>
    Promoted,

    /// <summary>Bascule faite. Les originaux existent toujours : on attend la confirmation de l'utilisateur.</summary>
    AwaitingConfirmation,
    DeletingOriginals,
    Completed,
    RollingBack,
    RolledBack,

    /// <summary>L'utilisateur clôt un déplacement qui ne peut plus ni avancer ni revenir. Aucun fichier n'est supprimé.</summary>
    Closing,
    Closed,
}

/// <summary>État d'un déplacement reconstruit depuis son journal.</summary>
public sealed record MoveJob
{
    public required Guid Id { get; init; }

    public required MovePlan Plan { get; init; }

    public required MoveStage Stage { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    public long CopiedBytes { get; init; }

    /// <summary>Vrai si l'application s'est arrêtée en cours de route : proposer Reprendre ou Annuler.</summary>
    public bool WasInterrupted { get; init; }

    /// <summary>Vrai si la reprise en avant est possible (sinon seule l'annulation l'est).</summary>
    public bool CanResume { get; init; }

    public bool CanRollBack { get; init; }

    /// <summary>
    /// Vrai si ni la suite ni le retour ne sont possibles (disque perdu, journal abîmé) : proposer « Retirer de la liste »,
    /// voir <see cref="IMoveService.SimulateCloseAsync"/>.
    /// </summary>
    public bool CanClose { get; init; }

    /// <summary>
    /// Emplacement réel de la copie. Peut différer de <see cref="MovePlan.DestinationPath"/> si ce nom a été pris
    /// par un autre élément pendant la copie (« nom (2) »).
    /// </summary>
    public string? CurrentDestinationPath { get; init; }

    /// <summary>
    /// Raison pour laquelle l'application ne peut plus agir sur ce déplacement (journal abîmé), sinon <c>null</c>.
    /// Rien n'est alors supprimé ni repris ; si même le plan est illisible, ses chemins valent « inconnu ».
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>Fichiers conservés volontairement (modifiés depuis la copie, etc.).</summary>
    public IReadOnlyList<ActionIssue> KeptFiles { get; init; } = [];
}

public sealed record FinalizePlan(Guid JobId);

public sealed record RollbackPlan(Guid JobId);

public sealed record ClosePlan(Guid JobId);

public interface IMoveService
{
    IReadOnlyList<KnownFolder> ListKnownFolders();

    Task<IReadOnlyList<MoveTarget>> ListTargetsAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Contrôle espace, droits, verrous, liste noire, OneDrive, santé des disques. Ne modifie rien.</summary>
    Task<Simulation<MovePlan>> SimulateAsync(
        MoveRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>Copie, vérifie, bascule, puis s'arrête à <see cref="MoveStage.AwaitingConfirmation"/>. Ne supprime aucun original.</summary>
    Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<MovePlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>Déplacements non terminés : interrompus ou en attente de confirmation.</summary>
    Task<IReadOnlyList<MoveJob>> ListOpenJobsAsync(CancellationToken cancellationToken);

    Task<ExecutionReport> ResumeAsync(Guid jobId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);

    Task<Simulation<FinalizePlan>> SimulateFinalizeAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Supprime les originaux un par un, seulement si l'original est inchangé ET si sa copie, relue, a la même empreinte.
    /// Tout autre fichier est conservé et signalé.
    /// </summary>
    Task<ExecutionReport> FinalizeAsync(
        ConfirmedPlan<FinalizePlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);

    Task<Simulation<RollbackPlan>> SimulateRollbackAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>Remet l'ancien emplacement en service. Les fichiers créés ou modifiés dans la copie ne sont jamais supprimés.</summary>
    Task<ExecutionReport> RollbackAsync(
        ConfirmedPlan<RollbackPlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>
    /// Retirer de la liste un déplacement sans issue. Bloqué tant que Reprendre, Confirmer ou Revenir en arrière est
    /// possible. Le récapitulatif dit où sont les fichiers.
    /// </summary>
    Task<Simulation<ClosePlan>> SimulateCloseAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Ne supprime aucun fichier. Si le disque de destination est perdu, les originaux restants sont remis en service à
    /// l'ancien emplacement. Un journal abîmé est rangé dans un sous-dossier, jamais supprimé.
    /// </summary>
    Task<ExecutionReport> CloseAsync(ConfirmedPlan<ClosePlan> plan, CancellationToken cancellationToken);
}
