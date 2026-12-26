using System.Security;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;

namespace PcOptimizer.Core.Startup;

/// <summary>
/// Active ou désactive un programme au démarrage, comme le Gestionnaire des tâches : rien n'est supprimé.
/// L'état annoncé à la fin vient toujours d'une relecture, jamais de la supposition que l'écriture a marché.
/// </summary>
public sealed class StartupService(
    IStartupInventory inventory,
    IStartupWriter writer,
    IElevatedClient elevated,
    IHistoryStore history,
    TimeProvider? time = null) : IStartupService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken)
    {
        var entries = await inventory.ListAsync(cancellationToken).ConfigureAwait(false);
        return [.. entries.Select(StartupProtection.Apply)];
    }

    public Simulation<StartupChangePlan> Simulate(StartupEntry entry, bool enable)
    {
        var target = StartupProtection.Apply(entry);
        var blockers = new List<string>();
        if (target.ProtectedReason is { } reason)
        {
            blockers.Add(reason);
        }

        if (target.IsEnabled == enable)
        {
            blockers.Add($"{target.Name} est déjà {State(enable)} au démarrage.");
        }

        var warnings = new List<string>();
        if (!enable && StartupProtection.FindWarning(target) is { } warning)
        {
            warnings.Add(warning);
        }

        if (enable && target.TargetMissing == true)
        {
            warnings.Add("Ce programme n'existe plus à l'emplacement enregistré : l'activer n'aura sans doute aucun effet.");
        }

        var recap = new ActionRecap
        {
            Title = Title(target, enable),
            Description = enable
                ? $"{target.Name} se lancera de nouveau en même temps que Windows."
                : $"{target.Name} ne se lancera plus en même temps que Windows. Il reste installé et vous pourrez l'ouvrir quand vous voulez.",
            Lines =
            [
                new("Programme", target.Name),
                new("Éditeur", Format.Text(target.Publisher)),
                new("Aujourd'hui", Capitalize(State(target.IsEnabled))),
                new("Après", Capitalize(State(enable))),
            ],
            Risk = warnings.Count > 0 ? RiskLevel.Low : RiskLevel.None,
            Reversibility = Reversibility.Reversible,
            RequiresElevation = NeedsElevation(target) && !elevated.IsElevated,
            Warnings = warnings,
            Blockers = blockers,
        };
        return new Simulation<StartupChangePlan>(new StartupChangePlan(target, enable), recap, _time);
    }

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<StartupChangePlan> plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var change = plan.Consume();

        // Lecture et écriture du registre : hors du thread de l'interface.
        return Task.Run(() => ExecuteAsync(change, cancellationToken), cancellationToken);
    }

    private async Task<ExecutionReport> ExecuteAsync(StartupChangePlan change, CancellationToken cancellationToken)
    {
        var (planned, enable) = change;
        var started = _time.GetUtcNow();

        // L'état a pu changer depuis le récapitulatif : on repart de l'entrée telle qu'elle est maintenant.
        var current = (await ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.Id == planned.Id);
        if (Refusal(planned, current, enable) is { } refusal)
        {
            return Report(ActionOutcome.Failed, refusal, new(VerificationState.Verified, "Rien n'a été modifié."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var error = await WriteAsync(current!, enable, cancellationToken).ConfigureAwait(false);

        // À partir d'ici l'écriture a pu avoir lieu : on vérifie et on consigne même si l'utilisateur annule.
        var actual = await ReadStateAsync(planned.Id).ConfigureAwait(false);
        ActionOutcome outcome;
        string summary;
        VerificationResult verification;
        if (actual == enable)
        {
            outcome = ActionOutcome.Succeeded;
            summary = enable
                ? $"{planned.Name} se lancera au prochain démarrage."
                : $"{planned.Name} ne se lancera plus au démarrage.";
            verification = new(VerificationState.Verified, $"Relecture faite : {planned.Name} est bien {State(enable)}.");
        }
        else if (error is not null)
        {
            outcome = error.Cancelled ? ActionOutcome.Cancelled : ActionOutcome.Failed;
            summary = error.Message;
            verification = actual is null
                ? new(VerificationState.NotVerifiable, "L'état actuel n'a pas pu être relu.")
                : new(VerificationState.Verified, $"Relecture faite : {planned.Name} est toujours {State(!enable)}.");
        }
        else if (actual is null)
        {
            outcome = ActionOutcome.Succeeded;
            summary = $"Le changement a été enregistré, mais l'état de {planned.Name} n'a pas pu être relu pour le confirmer.";
            verification = new(VerificationState.NotVerifiable, "L'état actuel n'a pas pu être relu.");
        }
        else
        {
            outcome = ActionOutcome.Failed;
            summary = $"Windows n'a pas gardé le changement : {planned.Name} est toujours {State(!enable)}.";
            verification = new(VerificationState.Mismatch, "La relecture ne montre pas le changement demandé.");
        }

        var report = Report(outcome, summary, verification);
        if (outcome == ActionOutcome.Failed && error?.Detail is { Length: > 0 } detail)
        {
            report = report with { Issues = [new("Détail technique", detail)] };
        }

        return outcome == ActionOutcome.Cancelled ? report : Record(report, planned, enable);

        ExecutionReport Report(ActionOutcome result, string text, VerificationResult check) => new()
        {
            Title = Title(planned, enable),
            Outcome = result,
            Summary = text,
            ProcessedCount = result == ActionOutcome.Succeeded ? 1 : 0,
            Verification = check,
            StartedAt = started,
            FinishedAt = _time.GetUtcNow(),
        };
    }

    private static string? Refusal(StartupEntry planned, StartupEntry? current, bool enable)
    {
        if (current is null)
        {
            return $"{planned.Name} n'est plus dans la liste de démarrage. Rien n'a été modifié.";
        }

        if (current.ProtectedReason is { } reason)
        {
            return reason + " Rien n'a été modifié.";
        }

        // Même nom mais autre programme : ce n'est plus ce que l'utilisateur a confirmé.
        if (!string.Equals(current.Command, planned.Command, StringComparison.OrdinalIgnoreCase))
        {
            return $"{planned.Name} a changé depuis l'affichage de la liste. Rien n'a été modifié : actualisez la liste et recommencez.";
        }

        return current.IsEnabled == enable ? $"{planned.Name} est déjà {State(enable)} au démarrage. Rien n'a été modifié." : null;
    }

    private sealed record WriteError(string Message, string? Detail = null, bool Cancelled = false);

    private async Task<WriteError?> WriteAsync(StartupEntry entry, bool enable, CancellationToken cancellationToken)
    {
        try
        {
            if (!NeedsElevation(entry))
            {
                writer.SetEnabled(entry, enable);
                return null;
            }

            var responses = await elevated
                .SendAsync([new SetMachineStartupEntryRequest(entry.Id, enable)], null, cancellationToken)
                .ConfigureAwait(false);
            return responses is [{ } response, ..]
                ? response.Status switch
                {
                    ElevatedStatus.Succeeded => null,
                    ElevatedStatus.Declined => new("Vous avez refusé l'accord administrateur de Windows. Rien n'a été modifié.", Cancelled: true),
                    ElevatedStatus.Cancelled => new("Action annulée. Rien n'a été modifié.", Cancelled: true),
                    _ => new("Windows a refusé le changement.", response.Message?.Trim()),
                }
                : new("La partie administrateur n'a pas répondu.");
        }
        catch (OperationCanceledException)
        {
            return new("Action annulée.", Cancelled: true);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException)
        {
            return new("Windows a refusé l'accès à ce réglage.", exception.Message);
        }
        catch (Exception exception)
        {
            // Toute autre erreur survient après une tentative d'écriture : il faut relire l'état et le consigner, pas interrompre.
            return new("Le changement n'a pas pu être enregistré.", exception.Message);
        }
    }

    /// <summary>État relu, ou <c>null</c> si l'entrée ou la liste est illisible.</summary>
    private async Task<bool?> ReadStateAsync(string id)
    {
        try
        {
            var entries = await inventory.ListAsync(CancellationToken.None).ConfigureAwait(false);
            return entries.FirstOrDefault(e => e.Id == id)?.IsEnabled;
        }
        catch (Exception)
        {
            // Quelle que soit l'erreur, la conclusion honnête est « non vérifié », et l'action doit encore être consignée.
            return null;
        }
    }

    private ExecutionReport Record(ExecutionReport report, StartupEntry entry, bool enable)
    {
        try
        {
            history.Append(new HistoryEntry
            {
                // Même identifiant que le rapport : une annulation peut ainsi compléter cette entrée au lieu de la doubler.
                Id = report.Id,
                Date = report.FinishedAt,
                Kind = HistoryKind.StartupChange,
                Title = report.Title,
                Summary = report.Summary,
                Outcome = report.Outcome,
                Issues = report.Issues,
                Undo = report.Outcome == ActionOutcome.Succeeded ? UndoPayloads.ForStartup(entry.Id, !enable) : null,
            });
            return report;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return report with
            {
                Issues =
                [
                    .. report.Issues,
                    new("Historique", "Cette action n'a pas pu être notée dans l'historique. Pour revenir en arrière, utilisez l'écran Démarrage."),
                ],
            };
        }
    }

    /// <summary>Les entrées communes à la machine passent toujours par le processus administrateur, jamais par l'écriture directe.</summary>
    private static bool NeedsElevation(StartupEntry entry) =>
        entry.RequiresElevation
        || entry.Source is StartupSource.RegistryMachine or StartupSource.RegistryMachine32 or StartupSource.FolderMachine;

    private static string Title(StartupEntry entry, bool enable) =>
        enable ? $"Activer {entry.Name} au démarrage" : $"Désactiver {entry.Name} au démarrage";

    private static string State(bool enabled) => enabled ? "activé" : "désactivé";

    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
