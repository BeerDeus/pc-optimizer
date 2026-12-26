using System.Runtime.InteropServices;
using System.Security;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Startup;
using PcOptimizer.Core.Startup.Parsing;

namespace PcOptimizer.Windows.Startup;

/// <summary>
/// Côté administrateur. Ne fait confiance qu'à l'identifiant reçu : l'entrée est retrouvée dans l'inventaire relu ici,
/// et tout ce qui n'est pas commun à la machine est refusé (l'administrateur peut être un autre compte).
/// </summary>
public sealed class SetMachineStartupEntryHandler(IStartupInventory inventory, IStartupWriter writer) : IElevatedRequestHandler
{
    public bool CanHandle(ElevatedRequest request) => request is SetMachineStartupEntryRequest;

    public async Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (request is not SetMachineStartupEntryRequest(var id, var enabled))
        {
            throw new ArgumentException("Demande inattendue.", nameof(request));
        }

        if (!StartupEntryId.TryParse(id, out var source, out _))
        {
            return Failure("Ce programme au démarrage est inconnu.");
        }

        if (!StartupEntryId.IsMachineWide(source))
        {
            return Failure("Ce programme est propre à un utilisateur : il se modifie sans droits administrateur.");
        }

        try
        {
            var entry = await FindAsync(id, cancellationToken).ConfigureAwait(false);
            if (entry is null)
            {
                return Failure("Ce programme ne fait plus partie des programmes au démarrage, ou n'a pas pu être relu.");
            }

            if (entry.ProtectedReason is { } reason)
            {
                return Failure($"« {entry.Name} » est protégé. {reason}");
            }

            if (entry.IsEnabled == enabled)
            {
                return Success($"« {entry.Name} » était déjà {State(enabled)}.", 0);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() => writer.SetEnabled(entry, enabled), CancellationToken.None).ConfigureAwait(false);

            // Une fois écrit, on vérifie toujours, même si l'annulation vient d'être demandée.
            var after = await FindAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (after is null)
            {
                return Failure($"Le changement pour « {entry.Name} » n'a pas pu être vérifié. Relancez l'analyse du démarrage.");
            }

            return after.IsEnabled == enabled
                ? Success($"« {entry.Name} » est maintenant {State(enabled)}.", 1)
                : Failure($"Windows n'a pas enregistré le changement pour « {entry.Name} ».");
        }
        catch (OperationCanceledException)
        {
            return new ElevatedResponse { Status = ElevatedStatus.Cancelled, Message = "Annulé : rien n'a été modifié." };
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException
            or SecurityException or ExternalException)
        {
            return Failure(e.Message);
        }
    }

    private async Task<StartupEntry?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var entries = await inventory.ListAsync(cancellationToken).ConfigureAwait(false);

        // La source réelle est revérifiée : l'identifiant seul vient de l'extérieur.
        return entries.FirstOrDefault(e => e.Id == id && StartupEntryId.IsMachineWide(e.Source));
    }

    private static string State(bool enabled) => enabled ? "activé au démarrage" : "désactivé au démarrage";

    private static ElevatedResponse Success(string message, int count) =>
        new() { Status = ElevatedStatus.Succeeded, Message = message, ProcessedCount = count };

    private static ElevatedResponse Failure(string message) =>
        new() { Status = ElevatedStatus.Failed, Message = message };
}
