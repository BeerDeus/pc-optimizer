using System.Text.Json.Serialization;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Core.Elevation;

/// <summary>
/// Liste FERMÉE des opérations que le processus administrateur accepte.
/// Règle : une demande ne contient jamais de chemin de fichier. Le processus élevé recalcule lui-même
/// toutes les cibles et repasse par la liste noire. Un processus malveillant qui détournerait le canal
/// ne pourrait donc rien demander de plus que ces opérations.
/// Autre règle : le processus élevé ne touche que des éléments communs à la machine, car sous un autre
/// compte administrateur ses dossiers personnels ne sont pas ceux de l'utilisateur.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(CreateRestorePointRequest), "restorePoint")]
[JsonDerivedType(typeof(AnalyzeSystemCleanupRequest), "analyzeCleanup")]
[JsonDerivedType(typeof(CleanSystemCategoryRequest), "clean")]
[JsonDerivedType(typeof(SetHibernationRequest), "hibernation")]
[JsonDerivedType(typeof(SetMachineStartupEntryRequest), "startup")]
[JsonDerivedType(typeof(ReadDeepDiagnosticsRequest), "deepDiagnostics")]
public abstract record ElevatedRequest;

/// <summary>Crée un point de restauration. Il ne sauvegarde PAS les fichiers personnels.</summary>
public sealed record CreateRestorePointRequest : ElevatedRequest;

/// <summary>Mesure les catégories illisibles sans droits administrateur (lecture seule).</summary>
public sealed record AnalyzeSystemCleanupRequest : ElevatedRequest;

/// <summary>Nettoie une catégorie système. Seules les catégories de <see cref="ElevatedCategories"/> sont admises.</summary>
public sealed record CleanSystemCategoryRequest(CleanupCategoryId Category) : ElevatedRequest
{
    /// <summary>
    /// Ancienne version de Windows seulement : nombre de fichiers personnels annoncés à l'utilisateur avant sa confirmation.
    /// Le processus élevé recompte et refuse s'il en trouve davantage, ou si rien n'a été annoncé.
    /// </summary>
    public int? AcknowledgedPersonalFiles { get; init; }
}

public sealed record SetHibernationRequest(bool Enabled) : ElevatedRequest;

/// <summary>Active ou désactive une entrée de démarrage commune à la machine, désignée par son identifiant d'inventaire.</summary>
public sealed record SetMachineStartupEntryRequest(string EntryId, bool Enabled) : ElevatedRequest;

/// <summary>Lit les compteurs SMART détaillés et la température du processeur (lecture seule).</summary>
public sealed record ReadDeepDiagnosticsRequest : ElevatedRequest;

public static class ElevatedCategories
{
    public static IReadOnlySet<CleanupCategoryId> Allowed { get; } = new HashSet<CleanupCategoryId>
    {
        CleanupCategoryId.WindowsTemp,
        CleanupCategoryId.WindowsUpdateCache,
        CleanupCategoryId.WindowsOld,
        CleanupCategoryId.ComponentStore,
    };
}

public enum ElevatedStatus
{
    Succeeded,
    Partial,
    Failed,
    Cancelled,

    /// <summary>L'utilisateur a refusé la fenêtre UAC.</summary>
    Declined,
}

/// <summary>Réponse à UNE demande. Les champs non concernés restent à <c>null</c>.</summary>
public sealed record ElevatedResponse
{
    public required ElevatedStatus Status { get; init; }

    public string? Message { get; init; }

    public long? FreedBytes { get; init; }

    public int ProcessedCount { get; init; }

    /// <summary>Vrai si l'action a commencé sans que l'on sache jusqu'où elle est allée.</summary>
    public bool IsUncertain { get; init; }

    public IReadOnlyList<ActionIssue> Issues { get; init; } = [];

    /// <summary>Tailles mesurées par <see cref="AnalyzeSystemCleanupRequest"/> ; <c>null</c> = inconnue.</summary>
    public IReadOnlyDictionary<CleanupCategoryId, long?>? CategorySizes { get; init; }

    /// <summary>Détail de chaque mesure de <see cref="AnalyzeSystemCleanupRequest"/>, y compris les notes à afficher.</summary>
    public IReadOnlyDictionary<CleanupCategoryId, CategoryMeasurement>? CategoryMeasurements { get; init; }

    /// <summary>Contrôle après action : <c>null</c> = pas pu être fait.</summary>
    public bool? IsVerified { get; init; }

    public DeepDiagnostics? DeepDiagnostics { get; init; }
}

/// <summary>Mesure d'une catégorie système par le processus administrateur.</summary>
public sealed record CategoryMeasurement
{
    /// <summary><c>null</c> = inconnue.</summary>
    public long? Bytes { get; init; }

    public int? Files { get; init; }

    /// <summary>Momentanément impossible à nettoyer ; voir <see cref="Note"/>.</summary>
    public bool IsBlocked { get; init; }

    public string? Note { get; init; }

    public int? PersonalFileCount { get; init; }

    public long? PersonalFileBytes { get; init; }
}

/// <summary>Côté application : exécute un lot de demandes avec une seule fenêtre UAC.</summary>
public interface IElevatedClient
{
    /// <summary>Vrai si l'application tourne déjà en administrateur.</summary>
    bool IsElevated { get; }

    /// <summary>
    /// Une réponse par demande, dans l'ordre. Refus de l'UAC = toutes en <see cref="ElevatedStatus.Declined"/>,
    /// sans exception. Le lot s'arrête au premier échec d'un point de restauration demandé.
    /// </summary>
    Task<IReadOnlyList<ElevatedResponse>> SendAsync(
        IReadOnlyList<ElevatedRequest> requests,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>Côté processus administrateur : exécute une demande.</summary>
public interface IElevatedRequestHandler
{
    bool CanHandle(ElevatedRequest request);

    Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}
