using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Core.Cleaning;

/// <summary>
/// Demande un point de restauration puis vérifie qu'il existe vraiment : Windows répond « réussi » même quand il ignore
/// la demande parce qu'un point a déjà été créé dans les dernières 24 heures.
/// </summary>
public sealed class RestorePointCreator(IRestorePointStore store, TimeProvider? time = null)
{
    public const string Description = "PC Optimizer : avant nettoyage";

    /// <summary>Phrase à montrer partout où un point de restauration est proposé.</summary>
    public const string Scope = "Il protège Windows, pas vos fichiers personnels.";

    private const int ServiceDisabled = 1058;

    private static readonly TimeSpan MinimumInterval = TimeSpan.FromHours(24);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public ElevatedResponse Create(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (store.IsProtectionEnabled() == false)
        {
            return ProtectionDisabled();
        }

        var startedAt = _time.GetUtcNow();
        var known = store.List()?.Select(p => p.SequenceNumber).ToHashSet();
        int code;
        try
        {
            code = store.Create(Description);
        }
        catch (IOException e)
        {
            return Failure("Le point de restauration n'a pas pu être créé. " + e.Message);
        }

        if (code == ServiceDisabled)
        {
            return ProtectionDisabled();
        }

        if (code != 0)
        {
            return Failure($"Windows a refusé de créer le point de restauration (code {code}).");
        }

        if (store.List() is not { } points)
        {
            return Failure("Windows n'a pas permis de vérifier que le point de restauration existe.");
        }

        // Sans liste de départ, seule la date permet de reconnaître un nouveau point (à la minute près).
        if (points.Any(p => known is null ? p.CreatedAt >= startedAt - TimeSpan.FromMinutes(1) : !known.Contains(p.SequenceNumber)))
        {
            return Success("Point de restauration créé. " + Scope);
        }

        var latest = points.Where(p => p.CreatedAt >= startedAt - MinimumInterval).MaxBy(p => p.CreatedAt);
        return latest is not null
            ? Success($"Windows n'en crée qu'un par 24 heures : le point du {Format.DateTime(latest.CreatedAt)} reste utilisable. " + Scope)
            : Failure("Windows a accepté la demande, mais aucun nouveau point de restauration n'a été trouvé.");
    }

    private static ElevatedResponse Success(string message) =>
        new() { Status = ElevatedStatus.Succeeded, ProcessedCount = 1, IsVerified = true, Message = message };

    private static ElevatedResponse ProtectionDisabled() =>
        Failure("La protection du système est désactivée dans Windows : aucun point de restauration ne peut être créé. "
            + "Vous pouvez l'activer dans Windows (rechercher « Créer un point de restauration ») ou continuer sans.");

    private static ElevatedResponse Failure(string message) => new() { Status = ElevatedStatus.Failed, Message = message };
}
