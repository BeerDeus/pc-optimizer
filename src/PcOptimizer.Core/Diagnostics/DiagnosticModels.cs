namespace PcOptimizer.Core.Diagnostics;

// Règle commune : une donnée indisponible vaut null (ou Unknown) et s'affiche « inconnu ». Jamais de valeur inventée.

public enum MediaKind
{
    Unknown,
    Ssd,
    Hdd,
}

public enum BusKind
{
    Unknown,
    Sata,
    Nvme,
    Usb,
    Sd,
    Raid,
    Virtual,
    Other,
}

public enum HealthState
{
    Unknown,
    Healthy,

    /// <summary>Usure ou signes à surveiller ; les actions restent possibles avec un avertissement.</summary>
    Warning,

    /// <summary>Panne annoncée : nettoyage et déplacement bloqués, sauvegarde recommandée.</summary>
    Unhealthy,
}

public sealed record DiskHealth
{
    public HealthState State { get; init; }

    /// <summary>Le disque annonce lui-même une panne prochaine (SMART).</summary>
    public bool? PredictsFailure { get; init; }

    public int? TemperatureCelsius { get; init; }

    /// <summary>Usure en % de la durée de vie annoncée (peut dépasser 100 en NVMe).</summary>
    public int? WearPercent { get; init; }

    /// <summary>NVMe : réserve de blocs restante, en %.</summary>
    public int? SparePercent { get; init; }

    public long? PowerOnHours { get; init; }

    public long? ReallocatedSectors { get; init; }

    public long? PendingSectors { get; init; }

    public long? UncorrectableErrors { get; init; }

    public static DiskHealth Unknown { get; } = new() { State = HealthState.Unknown };
}

public sealed record PhysicalDisk
{
    /// <summary>Numéro Windows (\\.\PhysicalDriveN).</summary>
    public required int Number { get; init; }

    public string? Model { get; init; }

    public MediaKind Media { get; init; }

    public BusKind Bus { get; init; }

    public long? SizeBytes { get; init; }

    public bool? IsRemovable { get; init; }

    public DiskHealth Health { get; init; } = DiskHealth.Unknown;

    /// <summary>Lettres hébergées, par exemple « C: ».</summary>
    public IReadOnlyList<string> DriveLetters { get; init; } = [];
}

public enum VolumeKind
{
    Unknown,
    Fixed,
    Removable,
    Network,
    Optical,
    Ram,
}

public sealed record VolumeInfo
{
    /// <summary>Racine, par exemple « C:\ ».</summary>
    public required string Root { get; init; }

    public string? Label { get; init; }

    public string? FileSystem { get; init; }

    public VolumeKind Kind { get; init; }

    public long? TotalBytes { get; init; }

    public long? FreeBytes { get; init; }

    public bool IsSystem { get; init; }

    /// <summary>Numéro de série du volume, pour le reconnaître après un redémarrage. Jamais exporté.</summary>
    public string? SerialNumber { get; init; }

    /// <summary>Disques physiques portant ce volume ; vide si inconnu.</summary>
    public IReadOnlyList<int> DiskNumbers { get; init; } = [];

    public double? UsedRatio =>
        TotalBytes is > 0 && FreeBytes is { } free ? 1d - ((double)free / TotalBytes.Value) : null;
}

public sealed record MemoryInfo
{
    public long? TotalBytes { get; init; }

    public long? AvailableBytes { get; init; }

    public long? CommitUsedBytes { get; init; }

    public long? CommitLimitBytes { get; init; }

    public int? SpeedMegahertz { get; init; }

    /// <summary>DDR3, DDR4, DDR5…</summary>
    public string? Type { get; init; }

    public int? ModuleCount { get; init; }

    public int? SlotCount { get; init; }

    public double? UsedRatio =>
        TotalBytes is > 0 && AvailableBytes is { } free ? 1d - ((double)free / TotalBytes.Value) : null;
}

public sealed record CpuInfo
{
    public string? Name { get; init; }

    public int? PhysicalCores { get; init; }

    public int? LogicalCores { get; init; }

    public int? MaxMegahertz { get; init; }

    /// <summary>Charge moyenne mesurée pendant l'analyse, entre 0 et 1.</summary>
    public double? Load { get; init; }

    public int? TemperatureCelsius { get; init; }
}

public sealed record GpuInfo
{
    public required string Name { get; init; }

    public long? DedicatedMemoryBytes { get; init; }

    public string? DriverVersion { get; init; }

    public DateTimeOffset? DriverDate { get; init; }
}

public sealed record OsInfo
{
    /// <summary>« Windows 11 Famille », « Windows 10 Professionnel »…</summary>
    public string? Name { get; init; }

    /// <summary>« 24H2 »…</summary>
    public string? DisplayVersion { get; init; }

    public int? Build { get; init; }

    public int? Revision { get; init; }

    public bool? Is64Bit { get; init; }

    /// <summary>Temps depuis le dernier vrai démarrage. Avec le démarrage rapide, « Arrêter » ne le remet pas à zéro.</summary>
    public TimeSpan? Uptime { get; init; }

    public bool? FastStartupEnabled { get; init; }

    public bool? RebootPending { get; init; }

    public bool? IsLaptop { get; init; }

    /// <summary>Nom du mode de gestion de l'alimentation actif.</summary>
    public string? PowerPlan { get; init; }
}

/// <summary>Processus regroupés par programme.</summary>
public sealed record ProcessUsage
{
    /// <summary>Nom du fichier sans extension.</summary>
    public required string Name { get; init; }

    /// <summary>Nom lisible du programme si disponible.</summary>
    public string? DisplayName { get; init; }

    public int InstanceCount { get; init; } = 1;

    /// <summary>Part du processeur total, entre 0 et 1.</summary>
    public double? CpuLoad { get; init; }

    public long? MemoryBytes { get; init; }

    /// <summary>Débit disque pendant la mesure.</summary>
    public long? DiskBytesPerSecond { get; init; }
}

/// <summary>Photographie complète du PC à un instant donné.</summary>
public sealed record DiagnosticSnapshot
{
    public required DateTimeOffset TakenAt { get; init; }

    public OsInfo Os { get; init; } = new();

    public CpuInfo Cpu { get; init; } = new();

    public MemoryInfo Memory { get; init; } = new();

    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];

    public IReadOnlyList<PhysicalDisk> Disks { get; init; } = [];

    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = [];

    public IReadOnlyList<ProcessUsage> Processes { get; init; } = [];

    /// <summary><c>null</c> si la liste n'a pas pu être lue.</summary>
    public IReadOnlyList<Startup.StartupEntry>? StartupEntries { get; init; }

    /// <summary>Vrai si les compteurs réservés aux administrateurs ont été lus.</summary>
    public bool IncludesDeepData { get; init; }

    /// <summary>Lectures qui ont échoué, en langage simple (ex. « Température du processeur »).</summary>
    public IReadOnlyList<string> Unavailable { get; init; } = [];

    public VolumeInfo? SystemVolume => Volumes.FirstOrDefault(v => v.IsSystem);

    public PhysicalDisk? SystemDisk =>
        SystemVolume is { DiskNumbers: { Count: > 0 } numbers }
            ? Disks.FirstOrDefault(d => d.Number == numbers[0])
            : null;
}

/// <summary>Données lues par le processus administrateur.</summary>
public sealed record DeepDiagnostics
{
    public IReadOnlyDictionary<int, DiskHealth> DiskHealthByNumber { get; init; } = new Dictionary<int, DiskHealth>();

    public int? CpuTemperatureCelsius { get; init; }
}
