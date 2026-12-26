using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.History;

public enum HistoryKind
{
    Cleanup,
    Hibernation,
    Move,
    MoveFinalized,
    MoveRolledBack,
    StartupChange,
    RestorePoint,
    Undo,
}

public enum UndoKind
{
    StartupChange,
    Hibernation,

    /// <summary>Déplacement en attente de confirmation : retour immédiat à l'ancien emplacement.</summary>
    MoveRollback,
}

/// <summary>Ce qu'il faut pour annuler. <paramref name="Payload"/> est interprété selon <paramref name="Kind"/>.</summary>
public sealed record UndoToken(UndoKind Kind, string Payload);

public sealed record HistoryEntry
{
    public required Guid Id { get; init; }

    public required DateTimeOffset Date { get; init; }

    public required HistoryKind Kind { get; init; }

    public required string Title { get; init; }

    public required string Summary { get; init; }

    public required ActionOutcome Outcome { get; init; }

    public long? FreedBytes { get; init; }

    public IReadOnlyList<ActionIssue> Issues { get; init; } = [];

    /// <summary><c>null</c> = annulation impossible, ce qui a été indiqué avant l'action.</summary>
    public UndoToken? Undo { get; init; }

    public DateTimeOffset? UndoneAt { get; init; }

    /// <summary>Espace libre avant et après, par racine de volume, pour le rapport avant/après.</summary>
    public IReadOnlyDictionary<string, long>? FreeBefore { get; init; }

    public IReadOnlyDictionary<string, long>? FreeAfter { get; init; }
}

public interface IHistoryStore
{
    void Append(HistoryEntry entry);

    void MarkUndone(Guid id, DateTimeOffset date);

    /// <summary>Du plus récent au plus ancien. Une ligne abîmée est ignorée, jamais bloquante.</summary>
    IReadOnlyList<HistoryEntry> Load();
}

public sealed record UndoPlan(HistoryEntry Entry);

public interface IUndoService
{
    bool CanUndo(HistoryEntry entry);

    Task<Simulation<UndoPlan>> SimulateAsync(HistoryEntry entry, CancellationToken cancellationToken);

    Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<UndoPlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>Comparaison entre la première photographie et l'état actuel.</summary>
public interface IBeforeAfterReport
{
    /// <summary>Rapport HTML autonome, sans donnée personnelle.</summary>
    string ToHtml(IReadOnlyList<HistoryEntry> entries, DateTimeOffset since);
}
