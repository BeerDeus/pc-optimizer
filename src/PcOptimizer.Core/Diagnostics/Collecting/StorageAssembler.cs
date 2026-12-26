using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>Réponses directes d'un disque physique. <c>null</c> = pas de réponse.</summary>
public sealed record DiskProbe
{
    public required int Number { get; init; }

    public StorageDeviceDescriptor? Device { get; init; }

    public bool? SeekPenalty { get; init; }

    public bool? SupportsTrim { get; init; }

    public long? SizeBytes { get; init; }

    public DiskHealthProbe Health { get; init; } = new();
}

/// <summary>Réponses de santé, lues à part : un disque lent à répondre ne doit pas masquer son identité.</summary>
public sealed record DiskHealthProbe
{
    public NvmeSmartLog? Nvme { get; init; }

    public int? TemperatureCelsius { get; init; }

    public bool? PredictsFailure { get; init; }

    /// <summary>Attributs joints à la réponse de prédiction de panne ; ils n'ont de sens qu'en SATA.</summary>
    public AtaSmartData? Ata { get; init; }
}

/// <summary>Disque vu par le service de stockage de Windows (MSFT_PhysicalDisk).</summary>
public sealed record WindowsDiskStatus
{
    public required int Number { get; init; }

    public string? Model { get; init; }

    public BusKind Bus { get; init; }

    public MediaKind Media { get; init; }

    public HealthState Health { get; init; }

    public long? SizeBytes { get; init; }
}

/// <summary>Données SMART réservées à l'administrateur, rattachées à leur disque.</summary>
public sealed record DeepDiskReadings
{
    public ReliabilityCounters? Counters { get; init; }

    public bool? PredictsFailure { get; init; }

    public AtaSmartData? Ata { get; init; }

    /// <summary>Rattache chaque source au numéro de disque. Une instance SMART non reconnue est ignorée plutôt que mal attribuée.</summary>
    /// <param name="counters">MSFT_StorageReliabilityCounter par numéro de disque.</param>
    /// <param name="statuses">MSStorageDriver_FailurePredictStatus.</param>
    /// <param name="sectors">MSStorageDriver_FailurePredictData.</param>
    /// <param name="drives">Win32_DiskDrive (Index, PNPDeviceID).</param>
    public static IReadOnlyDictionary<int, DeepDiskReadings> Combine(
        IReadOnlyDictionary<int, PropertyRow> counters,
        IReadOnlyList<PropertyRow> statuses,
        IReadOnlyList<PropertyRow> sectors,
        IReadOnlyList<PropertyRow> drives)
    {
        var readings = counters.ToDictionary(
            pair => pair.Key, pair => new DeepDiskReadings { Counters = HardwareRows.Reliability(pair.Value) });
        foreach (var (number, status) in Attribute(statuses, drives))
        {
            readings[number] = Current(number) with { PredictsFailure = status.Flag("PredictFailure") };
        }

        foreach (var (number, sector) in Attribute(sectors, drives))
        {
            readings[number] = Current(number) with { Ata = AtaSmartData.Parse(sector.Bytes("VendorSpecific")) };
        }

        return readings;

        DeepDiskReadings Current(int number) => readings.GetValueOrDefault(number) ?? new DeepDiskReadings();
    }

    private static IEnumerable<(int Number, PropertyRow Row)> Attribute(
        IReadOnlyList<PropertyRow> rows, IReadOnlyList<PropertyRow> drives) =>
        from row in rows
        let number = HardwareRows.DiskNumberOf(row.Text("InstanceName"), drives)
        where number is not null
        select (number.Value, row);
}

/// <summary>Réunit les réponses des disques, l'avis de Windows et les volumes.</summary>
public static class StorageAssembler
{
    public static StorageSnapshot Assemble(
        IReadOnlyList<DiskProbe> probes,
        IReadOnlyList<WindowsDiskStatus> windowsDisks,
        IReadOnlyList<VolumeInfo> volumes)
    {
        var disks = Join(probes, windowsDisks)
            .Select(pair => ToDisk(pair.Probe, pair.Windows, volumes))
            .ToList();
        return new StorageSnapshot(disks, [.. volumes.OrderBy(v => v.Root, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>Santé détaillée par disque, pour le processus administrateur.</summary>
    public static IReadOnlyDictionary<int, DiskHealth> AssembleDeepHealth(
        IReadOnlyList<DiskProbe> probes,
        IReadOnlyList<WindowsDiskStatus> windowsDisks,
        IReadOnlyDictionary<int, DeepDiskReadings> deep) =>
        Join(probes, windowsDisks).ToDictionary(
            pair => pair.Probe.Number,
            pair => EvaluateHealth(pair.Probe, pair.Windows, deep.GetValueOrDefault(pair.Probe.Number)));

    // Un disque connu de Windows mais absent des périphériques fait partie d'un espace de stockage : sa santé compte aussi.
    private static IEnumerable<(DiskProbe Probe, WindowsDiskStatus? Windows)> Join(
        IReadOnlyList<DiskProbe> probes, IReadOnlyList<WindowsDiskStatus> windowsDisks)
    {
        var probesByNumber = probes.DistinctBy(p => p.Number).ToDictionary(p => p.Number);
        var windowsByNumber = windowsDisks.DistinctBy(d => d.Number).ToDictionary(d => d.Number);
        return probesByNumber.Keys.Union(windowsByNumber.Keys).Order().Select(number => (
            probesByNumber.GetValueOrDefault(number) ?? new DiskProbe { Number = number },
            windowsByNumber.GetValueOrDefault(number)));
    }

    private static PhysicalDisk ToDisk(DiskProbe probe, WindowsDiskStatus? windows, IReadOnlyList<VolumeInfo> volumes)
    {
        var bus = BusOf(probe, windows);
        return new PhysicalDisk
        {
            Number = probe.Number,
            Model = probe.Device?.Model ?? windows?.Model,
            Bus = bus,
            Media = MediaOf(probe, windows),
            SizeBytes = probe.SizeBytes ?? windows?.SizeBytes,
            IsRemovable = bus is BusKind.Usb or BusKind.Sd ? true : probe.Device?.RemovableMedia,
            Health = EvaluateHealth(probe, windows, deep: null),
            DriveLetters =
            [
                .. volumes
                    .Where(v => v.DiskNumbers.Contains(probe.Number))
                    .Select(v => v.Root.TrimEnd('\\'))
                    .Order(StringComparer.OrdinalIgnoreCase),
            ],
        };
    }

    private static DiskHealth EvaluateHealth(DiskProbe probe, WindowsDiskStatus? windows, DeepDiskReadings? deep)
    {
        var bus = BusOf(probe, windows);
        return DiskHealthEvaluator.Evaluate(new DiskHealthReadings
        {
            Media = MediaOf(probe, windows),
            IsVirtual = bus == BusKind.Virtual,
            Nvme = probe.Health.Nvme,
            Ata = deep?.Ata ?? (bus == BusKind.Sata ? probe.Health.Ata : null),
            PredictsFailure = probe.Health.PredictsFailure == true ? true : deep?.PredictsFailure ?? probe.Health.PredictsFailure,
            WindowsStatus = windows?.Health ?? HealthState.Unknown,
            Counters = deep?.Counters,
            TemperatureCelsius = probe.Health.TemperatureCelsius,
        });
    }

    private static BusKind BusOf(DiskProbe probe, WindowsDiskStatus? windows) =>
        probe.Device?.Bus is { } bus and not BusKind.Unknown ? bus : windows?.Bus ?? BusKind.Unknown;

    private static MediaKind MediaOf(DiskProbe probe, WindowsDiskStatus? windows) =>
        DiskMediaResolver.Resolve(
            BusOf(probe, windows),
            probe.SeekPenalty,
            probe.SupportsTrim,
            windows?.Media ?? MediaKind.Unknown,
            probe.Device?.RemovableMedia ?? false);
}
