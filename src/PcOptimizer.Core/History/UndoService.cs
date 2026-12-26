using System.Runtime.CompilerServices;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Core.History;

/// <summary>
/// Annule une action de l'historique en rejouant l'action inverse par son propre service. La simulation de ce service
/// est reprise telle quelle dans le récapitulatif, et c'est ELLE qui est exécutée : ce que l'utilisateur a lu est ce qui est fait.
/// </summary>
public sealed class UndoService(
    IHistoryStore history,
    IStartupService startup,
    IHibernationService hibernation,
    IMoveService move,
    TimeProvider? time = null) : IUndoService
{
    private delegate Task<ExecutionReport> Runner(IProgress<OperationProgress>? progress, CancellationToken cancellationToken);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Relie un plan d'annulation à la simulation qu'il recouvre, sans l'exposer dans le contrat public.</summary>
    private readonly ConditionalWeakTable<UndoPlan, Runner> _prepared = [];

    public bool CanUndo(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry is { UndoneAt: null, Undo: { } token, Outcome: ActionOutcome.Succeeded or ActionOutcome.Partial }
            && UndoPayloads.IsReadable(token);
    }

    public Task<Simulation<UndoPlan>> SimulateAsync(HistoryEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Task.Run(() => PrepareAsync(entry, cancellationToken), cancellationToken);
    }

    public Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<UndoPlan> plan,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var undo = plan.Consume();
        return Task.Run(() => RunAsync(undo, progress, cancellationToken), cancellationToken);
    }

    private async Task<Simulation<UndoPlan>> PrepareAsync(HistoryEntry entry, CancellationToken cancellationToken)
    {
        if (!CanUndo(entry))
        {
            return Blocked(entry, entry.UndoneAt is null
                ? "Cette action ne peut pas être annulée."
                : "Cette action a déjà été annulée.");
        }

        // L'écran a pu garder une ancienne version de l'entrée.
        if (IsAlreadyUndone(entry.Id))
        {
            return Blocked(entry, "Cette action a déjà été annulée.");
        }

        var token = entry.Undo!;
        switch (token.Kind)
        {
            case UndoKind.StartupChange:
            {
                var undo = UndoPayloads.ReadStartup(token)!;
                var entries = await startup.ListAsync(cancellationToken).ConfigureAwait(false);
                return entries.FirstOrDefault(e => e.Id == undo.EntryId) is { } target
                    ? Wrap(entry, startup.Simulate(target, undo.RestoreEnabled), (p, _, ct) => startup.ExecuteAsync(p, ct))
                    : Blocked(entry, "Ce programme n'est plus dans la liste de démarrage : il a sans doute été désinstallé.");
            }

            case UndoKind.Hibernation:
            {
                var undo = UndoPayloads.ReadHibernation(token)!;
                var status = await hibernation.ReadAsync(cancellationToken).ConfigureAwait(false);
                return status.IsEnabled == undo.RestoreEnabled
                    ? Blocked(entry, $"La mise en veille prolongée est déjà {(undo.RestoreEnabled ? "activée" : "désactivée")}.")
                    : Wrap(entry, hibernation.Simulate(status, undo.RestoreEnabled), (p, _, ct) => hibernation.ExecuteAsync(p, ct));
            }

            default:
            {
                var undo = UndoPayloads.ReadMove(token)!;
                var simulation = await move.SimulateRollbackAsync(undo.JobId, cancellationToken).ConfigureAwait(false);
                return Wrap(entry, simulation, move.RollbackAsync);
            }
        }
    }

    private Simulation<UndoPlan> Wrap<TPlan>(
        HistoryEntry entry,
        Simulation<TPlan> inner,
        Func<ConfirmedPlan<TPlan>, IProgress<OperationProgress>?, CancellationToken, Task<ExecutionReport>> execute)
        where TPlan : class
    {
        var plan = new UndoPlan(entry);
        _prepared.Add(plan, (progress, cancellationToken) => execute(inner.Confirm(), progress, cancellationToken));

        // Tout le récapitulatif d'origine est repris (avertissements, blocages, accord administrateur) ; seul le titre change.
        return new Simulation<UndoPlan>(plan, inner.Recap with { Title = Title(entry) }, _time);
    }

    private Simulation<UndoPlan> Blocked(HistoryEntry entry, string reason) => new(
        new UndoPlan(entry),
        new ActionRecap
        {
            Title = Title(entry),
            Description = "Cette annulation n'est pas possible.",
            Reversibility = Reversibility.Reversible,
            Blockers = [reason],
        },
        _time);

    private async Task<ExecutionReport> RunAsync(UndoPlan plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var started = _time.GetUtcNow();
        if (!_prepared.TryGetValue(plan, out var run))
        {
            return NothingDone(plan.Entry, started, "Cette annulation n'a pas été préparée. Rouvrez l'Historique et recommencez.");
        }

        if (IsAlreadyUndone(plan.Entry.Id))
        {
            return NothingDone(plan.Entry, started, "Cette action a déjà été annulée. Rien n'a été modifié.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var inner = await run(progress, cancellationToken).ConfigureAwait(false);
        var report = inner with { Title = Title(plan.Entry) };
        return report.Outcome == ActionOutcome.Cancelled ? report : Record(plan.Entry, report);
    }

    private ExecutionReport Record(HistoryEntry undone, ExecutionReport report)
    {
        try
        {
            // Marqué d'abord : si l'écriture suivante échoue, une seconde annulation reste au moins impossible.
            if (report.Outcome == ActionOutcome.Succeeded)
            {
                history.MarkUndone(undone.Id, report.FinishedAt);
            }

            // Le service appelé a pu noter sa propre entrée sous l'identifiant du rapport : on la remplace en gardant ses mesures.
            var own = history.Load().FirstOrDefault(e => e.Id == report.Id);
            history.Append(new HistoryEntry
            {
                Id = report.Id,
                Date = report.FinishedAt,
                Kind = HistoryKind.Undo,
                Title = report.Title,
                Summary = report.Summary,
                Outcome = report.Outcome,
                FreedBytes = report.FreedBytes,
                Issues = report.Issues,
                FreeBefore = own?.FreeBefore,
                FreeAfter = own?.FreeAfter,
            });
            return report;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return report with
            {
                Issues = [.. report.Issues, new("Historique", "Le résultat de cette annulation n'a pas pu être noté dans l'historique.")],
            };
        }
    }

    private bool IsAlreadyUndone(Guid id) => history.Load().Any(e => e.Id == id && e.UndoneAt is not null);

    private ExecutionReport NothingDone(HistoryEntry entry, DateTimeOffset started, string reason) => new()
    {
        Title = Title(entry),
        Outcome = ActionOutcome.Failed,
        Summary = reason,
        Verification = new(VerificationState.Verified, "Rien n'a été modifié."),
        StartedAt = started,
        FinishedAt = _time.GetUtcNow(),
    };

    private static string Title(HistoryEntry entry) => $"Annuler : {entry.Title}";
}
