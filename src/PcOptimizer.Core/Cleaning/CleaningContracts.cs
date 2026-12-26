using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Cleaning;

public enum CleanupCategoryId
{
    /// <summary>Fichiers temporaires de l'utilisateur de plus de 7 jours.</summary>
    UserTemp,

    /// <summary>C:\Windows\Temp, plus de 7 jours.</summary>
    WindowsTemp,

    /// <summary>Caches des navigateurs. Jamais les mots de passe, cookies ou historique.</summary>
    BrowserCache,
    Thumbnails,
    WindowsUpdateCache,
    RecycleBin,
    WindowsOld,

    /// <summary>DISM StartComponentCleanup, sans ResetBase.</summary>
    ComponentStore,
}

/// <summary>Description fixe d'une catégorie, codée en dur.</summary>
public sealed record CleanupCategory
{
    public required CleanupCategoryId Id { get; init; }

    public required string Name { get; init; }

    /// <summary>Ce que c'est et ce qui se passe après, en langage simple.</summary>
    public required string Explanation { get; init; }

    public required RiskLevel Risk { get; init; }

    public required Reversibility Reversibility { get; init; }

    public bool RequiresElevation { get; init; }

    /// <summary>Vrai pour les actions système devant lesquelles on propose un point de restauration.</summary>
    public bool SuggestRestorePoint { get; init; }

    /// <summary>Invariant testé : jamais vrai si <see cref="Reversibility"/> est irréversible.</summary>
    public bool SelectedByDefault { get; init; }

    /// <summary>Sélection en un clic « Sélection conseillée » (peut inclure les temporaires anciens).</summary>
    public bool Recommended { get; init; }
}

public enum CategoryAvailability
{
    Available,

    /// <summary>Rien à nettoyer.</summary>
    Empty,

    /// <summary>Momentanément impossible (navigateur ouvert, mise à jour en cours) ; voir la note.</summary>
    Blocked,

    /// <summary>La taille n'est lisible qu'en administrateur.</summary>
    SizeUnknown,
}

public sealed record CleanupItem(string Path, long SizeBytes, DateTimeOffset LastWrite);

public sealed record CategoryAnalysis
{
    public required CleanupCategory Category { get; init; }

    public required CategoryAvailability Availability { get; init; }

    /// <summary>Espace récupérable estimé sur le disque ; <c>null</c> = inconnu.</summary>
    public long? EstimatedBytes { get; init; }

    public int? ItemCount { get; init; }

    /// <summary>Remarque affichable (« Chrome est ouvert : fermez-le pour vider son cache »).</summary>
    public string? Note { get; init; }

    /// <summary>Extrait des éléments concernés, du plus gros au plus petit, pour la vue détaillée.</summary>
    public IReadOnlyList<CleanupItem> LargestItems { get; init; } = [];

    /// <summary>
    /// Ancienne version de Windows seulement : fichiers personnels trouvés dans Windows.old\Users.
    /// <c>null</c> = pas encore vérifié, ce qui interdit la suppression.
    /// </summary>
    public int? PersonalFileCount { get; init; }

    public long? PersonalFileBytes { get; init; }

    /// <summary>
    /// Corbeille seulement : contenu relevé sur chaque disque interne. À l'exécution, un disque dont le contenu a changé
    /// n'est pas vidé.
    /// </summary>
    public IReadOnlyList<RecycleBinUsage>? RecycleBins { get; init; }
}

public sealed record CleanupPlan(IReadOnlyList<CategoryAnalysis> Categories, bool CreateRestorePoint);

public interface ICleanupService
{
    Task<IReadOnlyList<CategoryAnalysis>> AnalyzeAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Complète les tailles inconnues via le processus administrateur (une fenêtre UAC).</summary>
    Task<IReadOnlyList<CategoryAnalysis>> AnalyzeElevatedAsync(
        IReadOnlyList<CategoryAnalysis> current,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);

    /// <summary>Construit le récapitulatif. Bloque si le disque système est en mauvaise santé.</summary>
    Task<Simulation<CleanupPlan>> SimulateAsync(
        IReadOnlyList<CategoryAnalysis> selected,
        bool createRestorePoint,
        CancellationToken cancellationToken);

    /// <summary>Revalide chaque élément juste avant de le supprimer, puis mesure l'espace réellement libéré.</summary>
    Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<CleanupPlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}

/// <param name="FileSizeBytes">0 si le fichier n'existe pas, <c>null</c> si sa taille est illisible.</param>
public sealed record HibernationStatus(bool? IsEnabled, long? FileSizeBytes, bool? IsLaptop);

public sealed record HibernationPlan(bool Enable);

/// <summary>Option séparée du nettoyage, avec ses propres conséquences expliquées.</summary>
public interface IHibernationService
{
    Task<HibernationStatus> ReadAsync(CancellationToken cancellationToken);

    Simulation<HibernationPlan> Simulate(HibernationStatus status, bool enable);

    Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<HibernationPlan> plan, CancellationToken cancellationToken);
}
