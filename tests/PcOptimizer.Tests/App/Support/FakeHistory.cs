using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.History;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Historique en mémoire et annulation fictive.</summary>
internal sealed class FakeHistory : IHistoryStore, IUndoService, IBeforeAfterReport
{
    private const long Go = 1024L * 1024 * 1024;

    public List<HistoryEntry> Entries { get; } = [];

    public Exception? LoadError { get; set; }

    public DateTimeOffset? ExportedSince { get; private set; }

    /// <summary>Une action de chaque sorte, sur trois jours.</summary>
    public static IReadOnlyList<HistoryEntry> Samples { get; } =
    [
        Entry(new(2026, 3, 14, 9, 58, 0, TimeSpan.Zero), HistoryKind.Cleanup, "Nettoyer la sélection", "4,1 Go libérés. 3 éléments utilisés par d'autres programmes ont été laissés en place.", ActionOutcome.Partial) with
        {
            FreedBytes = 4 * Go,
            Issues = [new("Journal de l'antivirus", "Utilisé par un autre programme"), new("Cache de Chrome", "Navigateur ouvert : son cache est laissé en place.")],
        },
        Entry(new(2026, 3, 14, 9, 41, 0, TimeSpan.Zero), HistoryKind.StartupChange, "Désactiver Spotify au démarrage", "Spotify ne se lancera plus au démarrage.", ActionOutcome.Succeeded) with
        {
            Undo = UndoPayloads.ForStartup("PackagedApp|Spotify", restoreEnabled: true),
        },
        Entry(new(2026, 3, 13, 21, 4, 0, TimeSpan.Zero), HistoryKind.Move, "Déplacement de Images", "12 408 fichiers copiés vers D:\\Pictures. Les originaux sont gardés jusqu'à votre confirmation.", ActionOutcome.Succeeded) with
        {
            Undo = UndoPayloads.ForMove(FakeMoves.Awaiting.Id),
        },
        Entry(new(2026, 3, 13, 18, 20, 0, TimeSpan.Zero), HistoryKind.Hibernation, "Désactiver la mise en veille prolongée", "La mise en veille prolongée est désactivée : 1,6 Go libérés.", ActionOutcome.Succeeded) with
        {
            FreedBytes = 1717 * 1024 * 1024L,
            Undo = UndoPayloads.ForHibernation(restoreEnabled: true),
            UndoneAt = new DateTimeOffset(2026, 3, 13, 19, 2, 0, TimeSpan.Zero),
        },
        Entry(new(2026, 3, 9, 16, 15, 0, TimeSpan.Zero), HistoryKind.Cleanup, "Nettoyer la sélection", "L'accord administrateur a été refusé : rien n'a été supprimé.", ActionOutcome.Failed),
    ];

    public void Append(HistoryEntry entry) => Entries.Add(entry);

    public void MarkUndone(Guid id, DateTimeOffset date)
    {
        var index = Entries.FindIndex(e => e.Id == id);
        Entries[index] = Entries[index] with { UndoneAt = date };
    }

    public IReadOnlyList<HistoryEntry> Load() => LoadError is null ? [.. Entries.OrderByDescending(e => e.Date)] : throw LoadError;

    public bool CanUndo(HistoryEntry entry) =>
        entry is { UndoneAt: null, Undo: not null, Outcome: ActionOutcome.Succeeded or ActionOutcome.Partial };

    public Task<Simulation<UndoPlan>> SimulateAsync(HistoryEntry entry, CancellationToken cancellationToken) =>
        Task.FromResult(new Simulation<UndoPlan>(new UndoPlan(entry), new ActionRecap { Title = $"Annuler : {entry.Title}", Description = "Retour à l'état d'avant." }));

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<UndoPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        MarkUndone(plan.Consume().Entry.Id, new DateTimeOffset(2026, 3, 14, 11, 0, 0, TimeSpan.Zero));
        return Task.FromResult(new ExecutionReport
        {
            Title = plan.Recap.Title,
            Outcome = ActionOutcome.Succeeded,
            Summary = "Fait.",
            Verification = new(VerificationState.Verified, "Vérifié."),
        });
    }

    public string ToHtml(IReadOnlyList<HistoryEntry> entries, DateTimeOffset since)
    {
        ExportedSince = since;
        return "<!doctype html>";
    }

    private static HistoryEntry Entry(DateTimeOffset date, HistoryKind kind, string title, string summary, ActionOutcome outcome) =>
        new() { Id = Guid.NewGuid(), Date = date, Kind = kind, Title = title, Summary = summary, Outcome = outcome };
}

/// <summary>Le 14 mars 2026, date des PC fictifs.</summary>
internal sealed class FixedTime : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);
}
