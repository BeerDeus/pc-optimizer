using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Liste de démarrage en mémoire. Aucune clé de registre n'est lue ni écrite.</summary>
internal sealed class FakeStartup : IStartupService, IStartupIssues
{
    public Exception? Error { get; set; }

    public List<StartupEntry> Entries { get; set; } =
    [
        Entry("Microsoft OneDrive", "Microsoft Corporation", StartupSource.RegistryUser, true),
        Entry("Spotify", "Spotify AB", StartupSource.PackagedApp, true),
        Entry("Steam Client Bootstrapper", "Valve Corporation", StartupSource.RegistryUser, true),
        Entry("Realtek HD Audio Universal Service", "Realtek Semiconductor", StartupSource.RegistryMachine, true),
        Entry("SecurityHealthSystray", "Microsoft Corporation", StartupSource.RegistryMachine, true) with { ProtectedReason = StartupProtection.WindowsSecurityReason },
        Entry("Assistant de mise à jour de l'imprimante multifonction", null, StartupSource.ScheduledTask, true) with { TargetMissing = true },
        Entry("Microsoft Teams", "Microsoft Corporation", StartupSource.PackagedApp, false),
    ];

    public IReadOnlyList<ActionIssue> LastIssues { get; set; } = [new("Tâches planifiées de Windows", "Accès refusé sans droits administrateur.")];

    public Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken) =>
        Error is null ? Task.FromResult<IReadOnlyList<StartupEntry>>([.. Entries]) : Task.FromException<IReadOnlyList<StartupEntry>>(Error);

    public Simulation<StartupChangePlan> Simulate(StartupEntry entry, bool enable) => new(new StartupChangePlan(entry, enable), new ActionRecap
    {
        Title = $"{(enable ? "Activer" : "Désactiver")} {entry.Name} au démarrage",
        Description = $"{entry.Name} ne se lancera plus en même temps que Windows. Il reste installé et vous pourrez l'ouvrir quand vous voulez.",
        Reversibility = Reversibility.Reversible,
        Blockers = entry.ProtectedReason is { } reason ? [reason] : [],
    });

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<StartupChangePlan> plan, CancellationToken cancellationToken)
    {
        var (entry, enable) = plan.Consume();
        Entries = [.. Entries.Select(e => e.Id == entry.Id ? e with { IsEnabled = enable } : e)];
        return Task.FromResult(new ExecutionReport
        {
            Title = plan.Recap.Title,
            Outcome = ActionOutcome.Succeeded,
            Summary = "Changement fait.",
            Verification = new(VerificationState.Verified, "Relecture faite."),
        });
    }

    private static StartupEntry Entry(string name, string? publisher, StartupSource source, bool enabled) => new()
    {
        Id = $"{source}|{name}",
        Name = name,
        Publisher = publisher,
        Source = source,
        IsEnabled = enabled,
    };
}
