using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Startup;

public enum StartupSource
{
    RegistryUser,
    RegistryMachine,
    RegistryMachine32,
    FolderUser,
    FolderMachine,

    /// <summary>Application du Microsoft Store.</summary>
    PackagedApp,
    ScheduledTask,
}

public sealed record StartupEntry
{
    /// <summary>Identifiant stable « source|nom », recalculable par le processus administrateur.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Publisher { get; init; }

    /// <summary>Ligne de commande. Peut contenir un nom d'utilisateur : jamais exportée.</summary>
    public string? Command { get; init; }

    public string? ExecutablePath { get; init; }

    public required StartupSource Source { get; init; }

    public required bool IsEnabled { get; init; }

    /// <summary>Vrai si la cible n'existe plus sur le disque ; <c>null</c> si non vérifiable.</summary>
    public bool? TargetMissing { get; init; }

    public bool RequiresElevation { get; init; }

    /// <summary>Raison pour laquelle l'entrée ne doit pas être modifiée (antivirus, pilote…), sinon <c>null</c>.</summary>
    public string? ProtectedReason { get; init; }
}

public sealed record StartupChangePlan(StartupEntry Entry, bool Enable);

public interface IStartupInventory
{
    Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Écriture bas niveau, par le même mécanisme que le Gestionnaire des tâches (rien n'est supprimé).</summary>
public interface IStartupWriter
{
    void SetEnabled(StartupEntry entry, bool enabled);
}

public interface IStartupService
{
    Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Refuse les entrées protégées via <see cref="ActionRecap.Blockers"/>.</summary>
    Simulation<StartupChangePlan> Simulate(StartupEntry entry, bool enable);

    Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<StartupChangePlan> plan, CancellationToken cancellationToken);
}
