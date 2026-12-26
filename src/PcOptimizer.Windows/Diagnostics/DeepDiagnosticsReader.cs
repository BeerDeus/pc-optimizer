using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>
/// Compteurs SMART détaillés et température du processeur. Lecture seule, à exécuter dans le processus administrateur ;
/// sans ces droits, rien n'échoue : les données refusées restent inconnues.
/// </summary>
public sealed class DeepDiagnosticsReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    /// <exception cref="OperationCanceledException">Seule exception possible, si l'annulation a été demandée.</exception>
    public Task<DeepDiagnostics> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadCoreAsync(cancellationToken), cancellationToken);

    private static async Task<DeepDiagnostics> ReadCoreAsync(CancellationToken cancellationToken)
    {
        var probes = PhysicalDiskReader.ReadAllAsync(cancellationToken);
        var windowsDisks = PhysicalDiskReader.ReadWindowsStatusAsync(cancellationToken);
        var counters = BoundedRead.TryRunAsync(
            WmiReader.ReliabilityCounters, new Dictionary<int, PropertyRow>(), Timeout, cancellationToken);
        var statuses = QueryAsync(
            WmiReader.Wmi, "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus", cancellationToken);
        var sectors = QueryAsync(
            WmiReader.Wmi, "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData", cancellationToken);
        var drives = QueryAsync(WmiReader.Cimv2, "SELECT Index, PNPDeviceID FROM Win32_DiskDrive", cancellationToken);
        var zones = QueryAsync(WmiReader.Wmi, "SELECT * FROM MSAcpi_ThermalZoneTemperature", cancellationToken);
        await Task.WhenAll(probes, windowsDisks, counters, statuses, sectors, drives, zones).ConfigureAwait(false);

        var deep = DeepDiskReadings.Combine(
            await counters.ConfigureAwait(false),
            await statuses.ConfigureAwait(false),
            await sectors.ConfigureAwait(false),
            await drives.ConfigureAwait(false));
        return new DeepDiagnostics
        {
            DiskHealthByNumber = StorageAssembler.AssembleDeepHealth(
                await probes.ConfigureAwait(false), await windowsDisks.ConfigureAwait(false), deep),
            CpuTemperatureCelsius = HardwareRows.CpuTemperature(await zones.ConfigureAwait(false)),
        };
    }

    private static Task<IReadOnlyList<PropertyRow>> QueryAsync(string scope, string query, CancellationToken cancellationToken) =>
        BoundedRead.TryRunAsync(token => WmiReader.Query(scope, query, token), [], Timeout, cancellationToken);
}
