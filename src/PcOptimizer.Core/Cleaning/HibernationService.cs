using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;

namespace PcOptimizer.Core.Cleaning;

public sealed class HibernationService(
    IHibernationProbe probe, IElevatedClient elevated, IHistoryStore history, TimeProvider? time = null) : IHibernationService
{
    private const string Feature = "la mise en veille prolongée";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public Task<HibernationStatus> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(probe.Read, cancellationToken);

    public Simulation<HibernationPlan> Simulate(HibernationStatus status, bool enable)
    {
        ArgumentNullException.ThrowIfNull(status);
        var blockers = new List<string>();
        if (status.IsEnabled == enable)
        {
            blockers.Add(enable ? "La mise en veille prolongée est déjà activée." : "La mise en veille prolongée est déjà désactivée.");
        }

        var recap = new ActionRecap
        {
            Title = enable ? "Réactiver la mise en veille prolongée" : "Désactiver la mise en veille prolongée",
            Description = enable
                ? "Windows recrée son fichier de mise en veille sur le disque C:. La mise en veille prolongée et le démarrage rapide redeviennent possibles."
                : "Windows supprime le fichier où il enregistre votre session pour la mise en veille prolongée. Vos fichiers ne sont pas touchés.",
            Lines =
            [
                new("Fichier de mise en veille", Format.Size(status.FileSizeBytes)),
                .. enable ? Array.Empty<RecapLine>() :
                [
                    new("Mise en veille prolongée", "Ne sera plus proposée", RiskLevel.Low),
                    new("Démarrage rapide", "Désactivé : le PC peut démarrer un peu moins vite", RiskLevel.Low),
                ],
            ],
            EstimatedGainBytes = enable ? null : status.FileSizeBytes,
            Risk = enable ? RiskLevel.None : RiskLevel.Low,
            Reversibility = Reversibility.Reversible,
            RequiresElevation = true,
            Warnings = enable ? [] : PowerLossWarnings(status.IsLaptop),
            Blockers = blockers,
        };
        return new(new HibernationPlan(enable), recap, _time);
    }

    public async Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<HibernationPlan> plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var enable = plan.Consume().Enable;
        var startedAt = _time.GetUtcNow();
        var before = await Task.Run(probe.Read, CancellationToken.None).ConfigureAwait(false);
        var responses = await elevated.SendAsync([new SetHibernationRequest(enable)], null, cancellationToken).ConfigureAwait(false);
        var response = responses.Count == 1
            ? responses[0]
            : new() { Status = ElevatedStatus.Failed, Message = "Réponse inattendue du processus administrateur." };

        // Relu ici, sans se fier à la réponse : c'est l'état réel qui compte, même si le processus s'est arrêté en route.
        var after = await Task.Run(probe.Read, CancellationToken.None).ConfigureAwait(false);
        var changed = after.IsEnabled == enable && before.IsEnabled != enable;
        var succeeded = after.IsEnabled == enable || (after.IsEnabled is null && response.Status == ElevatedStatus.Succeeded);
        long? freed = succeeded && !enable && before.FileSizeBytes is { } was && after.FileSizeBytes is { } remains
            ? Math.Max(0, was - remains)
            : null;
        var report = new ExecutionReport
        {
            Title = !succeeded ? "La mise en veille prolongée n'a pas changé"
                : enable ? "Mise en veille prolongée réactivée" : "Mise en veille prolongée désactivée",
            Outcome = succeeded ? ActionOutcome.Succeeded
                : response.Status is ElevatedStatus.Cancelled or ElevatedStatus.Declined ? ActionOutcome.Cancelled
                : ActionOutcome.Failed,
            Summary = Summarize(enable, succeeded, freed, response),
            FreedBytes = freed,
            ProcessedCount = succeeded ? 1 : 0,
            Issues = response.Issues,
            Verification = after.IsEnabled switch
            {
                null => new(VerificationState.NotVerifiable, "Windows n'a pas permis de relire ce réglage."),
                _ when succeeded => new(VerificationState.Verified, "Réglage relu dans Windows : le changement est effectif."),
                _ => new(VerificationState.Mismatch, "Réglage relu dans Windows : il n'a pas changé."),
            },
            StartedAt = startedAt,
            FinishedAt = _time.GetUtcNow(),
        };
        var undo = changed ? new UndoToken(UndoKind.Hibernation, UndoPayload(before.IsEnabled ?? !enable)) : null;
        return HistoryRecorder.Record(history, report, HistoryKind.Hibernation, undo);
    }

    /// <summary>Contenu du <see cref="UndoToken"/> : l'état à rétablir.</summary>
    public static string UndoPayload(bool enabled) => enabled ? "on" : "off";

    /// <summary>État à rétablir, ou <c>null</c> si le contenu n'est pas reconnu.</summary>
    public static bool? ParseUndoPayload(string payload) => payload switch
    {
        "on" => true,
        "off" => false,
        _ => null,
    };

    private static string[] PowerLossWarnings(bool? isLaptop)
    {
        const string desktop = "Coupure de courant pendant la veille : le travail non enregistré sera perdu. "
            + "Aujourd'hui, Windows peut en garder une copie sur le disque ; il ne pourra plus.";
        const string laptop = "Batterie vide pendant la veille : le travail non enregistré sera perdu, "
            + "car Windows ne pourra plus le mettre à l'abri sur le disque.";
        const string critical = "Beaucoup de portables passent en veille prolongée quand la batterie est presque vide. "
            + "Ce ne sera plus possible : le PC s'éteindra ou se mettra en simple veille. "
            + "Vérifiez l'« action batterie critique » dans les options d'alimentation de Windows.";
        return isLaptop switch
        {
            false => [desktop],
            true => [laptop, critical],
            null => [desktop, "Si ce PC est un portable. " + laptop, critical],
        };
    }

    private static string Summarize(bool enable, bool succeeded, long? freed, ElevatedResponse response)
    {
        if (!succeeded)
        {
            return response.Status == ElevatedStatus.Declined
                ? "L'accord administrateur a été refusé : rien n'a été modifié."
                : response.Message ?? $"Le réglage de {Feature} n'a pas changé.";
        }

        if (enable)
        {
            return "La mise en veille prolongée est de nouveau activée.";
        }

        return freed is > 0
            ? $"La mise en veille prolongée est désactivée : {Format.Size(freed)} libérés."
            : "La mise en veille prolongée est désactivée.";
    }
}

/// <summary>Inscription dans l'historique : un échec d'écriture est signalé sans faire passer l'action pour ratée.</summary>
internal static class HistoryRecorder
{
    public static ExecutionReport Record(
        IHistoryStore history,
        ExecutionReport report,
        HistoryKind kind,
        UndoToken? undo = null,
        IReadOnlyDictionary<string, long>? freeBefore = null,
        IReadOnlyDictionary<string, long>? freeAfter = null)
    {
        try
        {
            history.Append(new HistoryEntry
            {
                Id = report.Id,
                Date = report.FinishedAt,
                Kind = kind,
                Title = report.Title,
                Summary = report.Summary,
                Outcome = report.Outcome,
                FreedBytes = report.FreedBytes,
                Issues = report.Issues,
                Undo = undo,
                FreeBefore = freeBefore,
                FreeAfter = freeAfter,
            });
            return report;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return report with
            {
                Issues = [.. report.Issues, new ActionIssue("Historique", "Cette action n'a pas pu y être inscrite. " + e.Message)],
            };
        }
    }
}
