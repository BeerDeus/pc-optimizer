namespace PcOptimizer.Core.Diagnostics;

/// <summary>Impact d'une cause sur la lenteur ou la fiabilité, du plus fort au plus faible.</summary>
public enum Impact
{
    Critical = 0,
    High = 1,
    Medium = 2,
    Low = 3,

    /// <summary>Simple information, sans action nécessaire.</summary>
    Info = 4,
}

public enum FindingKind
{
    /// <summary>Aucun logiciel, y compris celui-ci, ne peut corriger ce problème.</summary>
    Hardware,
    Storage,
    Software,
    System,
}

/// <summary>Écran où l'utilisateur peut agir.</summary>
public enum SuggestedScreen
{
    None,
    Diagnostic,
    DiskSpace,
    Cleanup,
    Move,
    Startup,
}

public sealed record Finding
{
    /// <summary>Identifiant stable, par exemple « disk.system.hdd ».</summary>
    public required string Id { get; init; }

    public required Impact Impact { get; init; }

    public required FindingKind Kind { get; init; }

    public required string Title { get; init; }

    /// <summary>Explication en langage simple.</summary>
    public required string Explanation { get; init; }

    /// <summary>Ce que l'utilisateur peut faire, ou <c>null</c>.</summary>
    public string? Recommendation { get; init; }

    /// <summary>Mesures qui justifient la conclusion, repliées par défaut dans l'UI.</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];

    public SuggestedScreen Screen { get; init; }
}

public enum OverallState
{
    Good,
    NeedsAttention,
    Urgent,

    /// <summary>Trop peu de données lisibles pour conclure.</summary>
    Unknown,
}

public sealed record Verdict
{
    public required OverallState State { get; init; }

    /// <summary>Phrase courte et honnête. Pas de score.</summary>
    public required string Headline { get; init; }

    public required string Summary { get; init; }

    /// <summary>Trié par impact décroissant.</summary>
    public required IReadOnlyList<Finding> Findings { get; init; }

    /// <summary>Vrai si la cause principale est matérielle : aucun nettoyage n'y changera grand-chose.</summary>
    public bool MainCauseIsHardware { get; init; }
}

public interface IVerdictEngine
{
    Verdict Evaluate(DiagnosticSnapshot snapshot);
}

/// <summary>Collecte la photographie du PC. Lecture seule, sans droits administrateur.</summary>
public interface IDiagnosticCollector
{
    Task<DiagnosticSnapshot> CollectAsync(IProgress<Common.OperationProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Lecture rapide des volumes et disques, utilisée par l'accueil, le déplacement et les contrôles de santé.</summary>
public interface IStorageInventory
{
    Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken);
}

public sealed record StorageSnapshot(IReadOnlyList<PhysicalDisk> Disks, IReadOnlyList<VolumeInfo> Volumes)
{
    public VolumeInfo? FindVolume(string path) =>
        Volumes
            .Where(v => path.StartsWith(v.Root, StringComparison.OrdinalIgnoreCase))
            .MaxBy(v => v.Root.Length);

    /// <summary>État le plus grave parmi les disques portant ce volume ; <c>Unknown</c> si aucun n'est identifié.</summary>
    public HealthState HealthOf(VolumeInfo volume)
    {
        var states = Disks.Where(d => volume.DiskNumbers.Contains(d.Number)).Select(d => d.Health.State).ToList();
        return states.Count == 0 ? HealthState.Unknown : states.Max();
    }
}

public interface IReportExporter
{
    /// <summary>Rapport HTML autonome (aucune ressource externe), sans donnée personnelle.</summary>
    string ToHtml(DiagnosticSnapshot snapshot, Verdict verdict);

    /// <summary>Rapport JSON, sans donnée personnelle.</summary>
    string ToJson(DiagnosticSnapshot snapshot, Verdict verdict);
}
