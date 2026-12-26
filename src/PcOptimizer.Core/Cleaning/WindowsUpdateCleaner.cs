using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Core.Cleaning;

/// <summary>
/// Vide SoftwareDistribution\Download. Les services ne sont arrêtés que s'ils tournaient, et sont toujours relancés
/// dans ce cas, même après une erreur ou une annulation.
/// </summary>
public sealed class WindowsUpdateCleaner(CleanupEngine engine, IUpdateActivityReader updates, IServiceController services)
{
    private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Services qui écrivent dans ce dossier.</summary>
    public static IReadOnlyList<string> Services { get; } = ["wuauserv", "bits"];

    /// <summary>Phrase à afficher si le nettoyage n'est pas possible maintenant, sinon <c>null</c>.</summary>
    public static string? BlockingReason(UpdateActivity activity) => activity switch
    {
        UpdateActivity.None => null,
        UpdateActivity.Installing => "Windows installe une mise à jour. Réessayez quand elle sera terminée.",
        UpdateActivity.RebootPending => "Windows attend un redémarrage pour finir une mise à jour. Redémarrez votre PC, puis réessayez.",
        _ => "L'état de Windows Update n'a pas pu être vérifié. Par sécurité, rien n'est supprimé.",
    };

    public CategoryMeasurement Measure(Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        var reason = BlockingReason(updates.Read());
        var measure = engine.Measure(CleanupCategoryId.WindowsUpdateCache, null, progress, cancellationToken);
        return CategoryMeasurements.From(measure) with { IsBlocked = reason is not null, Note = reason };
    }

    public ElevatedResponse Clean(Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        if (BlockingReason(updates.Read()) is { } reason)
        {
            return Failure(reason);
        }

        var toRestart = new Stack<string>();
        var issues = new List<ActionIssue>();
        ElevatedResponse response;
        try
        {
            response = StopThenClean(toRestart, progress, cancellationToken);
        }
        catch (ServiceControlException e)
        {
            response = Failure("Windows Update n'a pas pu être mis en pause : rien n'a été supprimé. " + e.Message);
        }
        catch (OperationCanceledException)
        {
            response = new() { Status = ElevatedStatus.Cancelled, Message = "Annulé avant toute suppression." };
        }
        finally
        {
            while (toRestart.TryPop(out var service))
            {
                Restart(service, issues);
            }
        }

        return issues.Count == 0 ? response : response with
        {
            Status = response.Status == ElevatedStatus.Succeeded ? ElevatedStatus.Partial : response.Status,
            Issues = [.. issues, .. response.Issues],
        };
    }

    private ElevatedResponse StopThenClean(Stack<string> toRestart, Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        foreach (var service in Services)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (services.GetState(service))
            {
                case ServiceRunState.Running:
                    // Noté avant l'arrêt : un arrêt qui dépasse le délai peut aboutir plus tard.
                    toRestart.Push(service);
                    services.Stop(service, ServiceTimeout);
                    break;
                case ServiceRunState.Changing:
                    throw new ServiceControlException($"Le service « {service} » est en train de démarrer ou de s'arrêter. Réessayez dans un instant.");
                default:
                    break;
            }
        }

        // Une installation a pu commencer entre-temps. Windows Update n'est plus interrogé : cela relancerait son service.
        if (BlockingReason(updates.ReadWithoutService()) is { } reason)
        {
            return Failure(reason);
        }

        return Services.Any(s => services.GetState(s) is ServiceRunState.Running or ServiceRunState.Changing)
            ? Failure("Windows a relancé la mise à jour pendant la préparation : rien n'a été supprimé. Réessayez plus tard.")
            : CategoryMeasurements.ToResponse(
                CleanupCategoryId.WindowsUpdateCache,
                engine.Clean(CleanupCategoryId.WindowsUpdateCache, null, progress, cancellationToken));
    }

    private void Restart(string service, List<ActionIssue> issues)
    {
        try
        {
            services.EnsureRunning(service, ServiceTimeout);
        }
        catch (ServiceControlException e)
        {
            issues.Add(new($"Service Windows « {service} »",
                "Il n'a pas pu être relancé après le nettoyage. Redémarrez votre PC pour le remettre en marche. " + e.Message));
        }
    }

    private static ElevatedResponse Failure(string message) => new() { Status = ElevatedStatus.Failed, Message = message };
}

internal static class CategoryMeasurements
{
    public static CategoryMeasurement From(CleanupMeasure measure) => new()
    {
        Bytes = measure.IsIncomplete ? null : measure.Bytes,
        Files = measure.IsIncomplete ? null : measure.Files,
        Note = measure.Skipped.ContainsKey(SkipReason.Relocated) ? SkipReasons.Describe(SkipReason.Relocated) : null,
    };

    public static ElevatedResponse ToResponse(CleanupCategoryId category, CleanupRun run) => new()
    {
        Status = run.IsCancelled ? ElevatedStatus.Cancelled
            : run.SkippedCount > 0 || run.IsVerified != true ? ElevatedStatus.Partial
            : ElevatedStatus.Succeeded,
        FreedBytes = run.FreedBytes,
        ProcessedCount = run.DeletedFiles,
        Issues = SkipReasons.ToIssues(CleanupCatalog.Get(category).Name, run.Skipped),
        IsVerified = run.IsVerified,
    };
}
