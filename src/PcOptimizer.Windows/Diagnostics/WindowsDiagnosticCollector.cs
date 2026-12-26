using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>
/// Photographie du PC, en lecture seule et sans droits administrateur. Toutes les sources sont isolées :
/// ce qui échoue est nommé dans <see cref="DiagnosticSnapshot.Unavailable"/>.
/// </summary>
/// <param name="storage">Lecture des disques et volumes.</param>
/// <param name="startup">Programmes au démarrage ; <c>null</c> si la lecture n'est pas disponible.</param>
public sealed class WindowsDiagnosticCollector(IStorageInventory storage, IStartupInventory? startup = null) : IDiagnosticCollector
{
    private static readonly TimeSpan MeasurementWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan QuickTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StorageTimeout = TimeSpan.FromSeconds(20);

    public Task<DiagnosticSnapshot> CollectAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => CollectCoreAsync(progress, cancellationToken), cancellationToken);

    private async Task<DiagnosticSnapshot> CollectCoreAsync(
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var takenAt = DateTimeOffset.Now;
        var runner = new SourceRunner(progress, startup is null ? 8 : 9, cancellationToken);

        // Les mesures d'activité passent d'abord : lancées avec les autres, elles mesureraient surtout le travail de cette analyse.
        var processes = runner.RunAsync<IReadOnlyList<ProcessUsage>>(
            "Mesure des programmes en cours", "Programmes en cours", [], QuickTimeout,
            token => ProcessReader.MeasureAsync(MeasurementWindow, token));
        var cpu = runner.RunAsync(
            "Mesure de l'activité du processeur", "Processeur", new CpuInfo(), QuickTimeout,
            token => MeasureCpuAsync(runner, token));
        var os = runner.RunAsync(
            "Lecture de la version de Windows", "Version et réglages de Windows", new OsInfo(), QuickTimeout,
            _ => Task.FromResult(SystemReader.ReadOs()));
        var memory = runner.RunAsync(
            "Lecture de la mémoire", "Mémoire", new MemoryInfo(), QuickTimeout,
            _ => Task.FromResult(SystemReader.ReadMemory()));
        await Task.WhenAll(processes, cpu, os, memory).ConfigureAwait(false);

        var disks = runner.RunAsync(
            "Lecture des disques et de leur état", UnavailableReadings.Storage, new StorageSnapshot([], []), StorageTimeout,
            storage.ReadAsync);
        var gpus = runner.RunAsync(
            "Lecture de la carte graphique", "Carte graphique", [], WmiTimeout,
            token => WmiAsync(SystemReader.ReadGpus, token));
        var modules = runner.RunAsync(
            "Lecture des barrettes de mémoire", "Type et vitesse de la mémoire", new MemoryModules(null, null, null, null), WmiTimeout,
            token => WmiAsync(SystemReader.ReadMemoryModules, token));
        var chassis = runner.RunAsync(
            "Lecture du type d'ordinateur", "Type d'ordinateur (portable ou fixe)", [], WmiTimeout,
            // Sans châssis déclaré, la présence d'une batterie donne encore la réponse : ce n'est pas un échec.
            token => BoundedRead.TryRunAsync(SystemReader.ReadChassisTypes, [], WmiTimeout - TimeSpan.FromSeconds(1), token));
        var entries = startup is null
            ? Task.FromResult<IReadOnlyList<StartupEntry>?>(null)
            : runner.RunAsync<IReadOnlyList<StartupEntry>?>(
                "Lecture des programmes au démarrage", UnavailableReadings.Startup, null, WmiTimeout,
                async token => await startup.ListAsync(token).ConfigureAwait(false));
        await Task.WhenAll(disks, gpus, modules, chassis, entries).ConfigureAwait(false);

        var osInfo = await os.ConfigureAwait(false);
        var memoryModules = await modules.ConfigureAwait(false);
        var inventory = await disks.ConfigureAwait(false);
        var snapshot = new DiagnosticSnapshot
        {
            TakenAt = takenAt,
            Os = osInfo with { IsLaptop = SystemFacts.IsLaptop(await chassis.ConfigureAwait(false), osInfo.IsLaptop) },
            Cpu = await cpu.ConfigureAwait(false),
            Memory = await memory.ConfigureAwait(false) with
            {
                Type = memoryModules.Type,
                SpeedMegahertz = memoryModules.SpeedMegahertz,
                ModuleCount = memoryModules.ModuleCount,
                SlotCount = memoryModules.SlotCount,
            },
            Gpus = await gpus.ConfigureAwait(false),
            Disks = inventory.Disks,
            Volumes = inventory.Volumes,
            Processes = await processes.ConfigureAwait(false),
            StartupEntries = await entries.ConfigureAwait(false),
        };
        return snapshot with { Unavailable = UnavailableReadings.Describe(snapshot, runner.Failures) };
    }

    private static async Task<CpuInfo> MeasureCpuAsync(SourceRunner runner, CancellationToken cancellationToken)
    {
        var cpu = SystemReader.ReadCpu();
        var start = SystemReader.ReadCpuTimes();
        await Task.Delay(MeasurementWindow, cancellationToken).ConfigureAwait(false);
        var load = start is { } first && SystemReader.ReadCpuTimes() is { } last ? ActivityCalculator.CpuLoad(first, last) : null;
        if (load is null)
        {
            runner.ReportFailure("Charge du processeur");
        }

        return cpu with { Load = load };
    }

    private static Task<T> WmiAsync<T>(Func<CancellationToken, T> read, CancellationToken cancellationToken) =>
        BoundedRead.RunAsync(read, WmiTimeout, cancellationToken);
}
