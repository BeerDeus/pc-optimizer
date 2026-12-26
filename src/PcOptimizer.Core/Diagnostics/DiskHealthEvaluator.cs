using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Core.Diagnostics;

/// <summary>Compteurs de fiabilité tenus par Windows, lisibles en administrateur.</summary>
public sealed record ReliabilityCounters
{
    public int? TemperatureCelsius { get; init; }

    public int? WearPercent { get; init; }

    public long? PowerOnHours { get; init; }

    public long? UncorrectedErrors { get; init; }
}

/// <summary>Toutes les lectures de santé disponibles pour un disque. Chaque champ <c>null</c> = source muette.</summary>
public sealed record DiskHealthReadings
{
    public MediaKind Media { get; init; }

    /// <summary>Un disque virtuel se dit toujours sain : son avis favorable n'apprend rien sur le vrai disque.</summary>
    public bool IsVirtual { get; init; }

    public NvmeSmartLog? Nvme { get; init; }

    public AtaSmartData? Ata { get; init; }

    /// <summary>Réponse du disque à « annoncez-vous une panne ? ».</summary>
    public bool? PredictsFailure { get; init; }

    /// <summary>Avis de Windows (MSFT_PhysicalDisk.HealthStatus).</summary>
    public HealthState WindowsStatus { get; init; }

    public ReliabilityCounters? Counters { get; init; }

    public int? TemperatureCelsius { get; init; }
}

/// <summary>
/// Règle unique de santé d'un disque : la panne annoncée l'emporte, puis les signes d'usure ;
/// « sain » exige qu'au moins une source fiable le dise, sinon l'état est inconnu.
/// </summary>
public static class DiskHealthEvaluator
{
    public const int WearWarningPercent = 90;

    public static DiskHealth Evaluate(DiskHealthReadings readings)
    {
        var (nvme, ata, counters) = (readings.Nvme, readings.Ata, readings.Counters);
        var health = new DiskHealth
        {
            PredictsFailure = AnyTrue(readings.PredictsFailure, nvme?.AnnouncesFailure),
            TemperatureCelsius = nvme?.TemperatureCelsius
                ?? readings.TemperatureCelsius ?? ata?.TemperatureCelsius ?? counters?.TemperatureCelsius,
            WearPercent = nvme?.WearPercent
                ?? (readings.Media == MediaKind.Ssd ? ata?.SsdWearPercent ?? counters?.WearPercent : null),
            SparePercent = nvme?.SparePercent,
            PowerOnHours = nvme?.PowerOnHours ?? ata?.PowerOnHours ?? counters?.PowerOnHours,
            ReallocatedSectors = ata?.ReallocatedSectors,
            PendingSectors = ata?.PendingSectors,
            UncorrectableErrors = Highest(nvme?.MediaErrors, ata?.UncorrectableErrors, counters?.UncorrectedErrors),
        };

        var saysHealthy = !readings.IsVirtual
            && (nvme is not null
                || readings.PredictsFailure == false
                || readings.WindowsStatus == HealthState.Healthy
                || ata?.HasReliabilityCounters == true);
        var announced = readings.WindowsStatus is HealthState.Warning or HealthState.Unhealthy
            ? readings.WindowsStatus
            : HealthState.Unknown;
        // Les avertissements NVMe graves passent par PredictsFailure ; les autres (température, mémoire tampon) sont à surveiller.
        var nvmeWarning = nvme is { CriticalWarning: not NvmeCriticalWarning.None } ? HealthState.Warning : HealthState.Unknown;
        return health with
        {
            State = Worst(FromValues(health), announced, nvmeWarning, saysHealthy ? HealthState.Healthy : HealthState.Unknown),
        };
    }

    /// <summary>
    /// Fusionne deux lectures du même disque. L'état le plus grave est conservé : une lecture détaillée rassurante
    /// n'efface jamais une panne annoncée par l'autre.
    /// </summary>
    public static DiskHealth Merge(DiskHealth standard, DiskHealth deep)
    {
        var merged = new DiskHealth
        {
            PredictsFailure = AnyTrue(standard.PredictsFailure, deep.PredictsFailure),
            TemperatureCelsius = deep.TemperatureCelsius ?? standard.TemperatureCelsius,
            WearPercent = (int?)Highest(standard.WearPercent, deep.WearPercent),
            SparePercent = deep.SparePercent ?? standard.SparePercent,
            PowerOnHours = Highest(standard.PowerOnHours, deep.PowerOnHours),
            ReallocatedSectors = Highest(standard.ReallocatedSectors, deep.ReallocatedSectors),
            PendingSectors = Highest(standard.PendingSectors, deep.PendingSectors),
            UncorrectableErrors = Highest(standard.UncorrectableErrors, deep.UncorrectableErrors),
        };
        return merged with { State = Worst(standard.State, deep.State, FromValues(merged)) };
    }

    /// <summary>Complète une photographie avec les données lues par le processus administrateur.</summary>
    public static DiagnosticSnapshot Merge(DiagnosticSnapshot snapshot, DeepDiagnostics deep)
    {
        var disks = snapshot.Disks
            .Select(d => deep.DiskHealthByNumber.TryGetValue(d.Number, out var health)
                ? d with { Health = Merge(d.Health, health) }
                : d)
            .ToList();
        var merged = snapshot with
        {
            Disks = disks,
            Cpu = snapshot.Cpu with { TemperatureCelsius = deep.CpuTemperatureCelsius ?? snapshot.Cpu.TemperatureCelsius },
            IncludesDeepData = true,
        };
        return merged with { Unavailable = Collecting.UnavailableReadings.Refresh(snapshot, merged) };
    }

    private static HealthState FromValues(DiskHealth health)
    {
        if (health.PredictsFailure == true)
        {
            return HealthState.Unhealthy;
        }

        return health.WearPercent >= WearWarningPercent
            || health.ReallocatedSectors > 0
            || health.PendingSectors > 0
            || health.UncorrectableErrors > 0
                ? HealthState.Warning
                : HealthState.Unknown;
    }

    private static HealthState Worst(params ReadOnlySpan<HealthState> states)
    {
        var worst = HealthState.Unknown;
        foreach (var state in states)
        {
            worst = state > worst ? state : worst;
        }

        return worst;
    }

    private static bool? AnyTrue(bool? first, bool? second) =>
        first == true || second == true ? true : first ?? second;

    private static long? Highest(params ReadOnlySpan<long?> values)
    {
        long? highest = null;
        foreach (var value in values)
        {
            highest = value is { } v && (highest is null || v > highest) ? v : highest;
        }

        return highest;
    }
}
