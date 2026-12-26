using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Startup;
using PcOptimizer.Core.Startup.Parsing;

namespace PcOptimizer.Windows.Startup;

/// <summary>
/// Active ou désactive comme le Gestionnaire des tâches : seule la marque « désactivé » change.
/// La clé Run, le raccourci et la tâche ne sont jamais supprimés, d'où un retour en arrière toujours possible.
/// </summary>
/// <param name="inventory">Relu juste avant chaque écriture : l'entrée doit encore exister et ne pas être protégée.</param>
public sealed class WindowsStartupWriter(WindowsStartupInventory inventory) : IStartupWriter
{
    /// <exception cref="InvalidOperationException">Entrée inconnue, disparue ou protégée.</exception>
    /// <exception cref="UnauthorizedAccessException">Droits insuffisants.</exception>
    public void SetEnabled(StartupEntry entry, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(entry);
        StaThread.Run(() =>
        {
            Apply(entry, enabled);
            return true;
        }).GetAwaiter().GetResult();
    }

    private void Apply(StartupEntry requested, bool enabled)
    {
        if (!StartupEntryId.TryParse(requested.Id, out var source, out var name) || source != requested.Source)
        {
            throw new InvalidOperationException("Ce programme au démarrage est inconnu.");
        }

        var current = inventory.ReadSource(source, new List<ActionIssue>(), CancellationToken.None)
            .FirstOrDefault(e => e.Id == requested.Id)
            ?? throw new InvalidOperationException($"« {requested.Name} » ne fait plus partie des programmes au démarrage.");
        if ((current.ProtectedReason ?? requested.ProtectedReason) is { } reason)
        {
            throw new InvalidOperationException($"« {current.Name} » est protégé. {reason}");
        }

        if (current.IsEnabled == enabled)
        {
            return;
        }

        try
        {
            switch (source)
            {
                case StartupSource.PackagedApp:
                    WritePackagedApp(name, enabled);
                    break;
                case StartupSource.ScheduledTask:
                    inventory.Tasks.SetEnabled(name, enabled);
                    break;
                default:
                    WriteApproval(source, name, enabled);
                    break;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException)
        {
            throw new UnauthorizedAccessException(
                current.RequiresElevation
                    ? "Il faut l'accord administrateur de Windows pour modifier ce programme."
                    : "Windows a refusé la modification de ce programme.",
                e);
        }
    }

    private void WriteApproval(StartupSource source, string name, bool enabled)
    {
        var (root, path) = inventory.Locations.ApprovedKey(source);
        using var key = root.OpenOrCreate(path);
        var value = StartupApprovedValue.Encode(enabled, DateTimeOffset.UtcNow, key.GetValue(name) as byte[]);
        key.SetValue(name, value, RegistryValueKind.Binary);
    }

    private void WritePackagedApp(string name, bool enabled)
    {
        // Jamais de création : la clé appartient à l'application installée.
        using var key = inventory.Locations.User.OpenWrite($@"{StartupLocations.PackagedApps}\{name}")
            ?? throw new InvalidOperationException("Cette application n'est plus installée.");
        var state = enabled ? PackagedStartupState.Enabled : PackagedStartupState.DisabledByUser;
        key.SetValue(PackagedStartup.StateValue, (int)state, RegistryValueKind.DWord);
    }
}
