using PcOptimizer.Core.Startup;

namespace PcOptimizer.Core.Diagnostics;

// Modèle du rapport exporté : LISTE BLANCHE. Ajouter un champ ici est une décision de confidentialité.
// N'y figurent jamais : étiquette et numéro de série des volumes, ligne de commande, emplacement d'un programme,
// identifiant d'une entrée de démarrage, nom du compte ou du PC.

internal sealed record ReportModel
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Tool { get; init; } = "PC Optimizer";

    /// <summary>En UTC : le fuseau horaire n'apporte rien au diagnostic.</summary>
    public required DateTimeOffset TakenAt { get; init; }

    public required ReportVerdict Verdict { get; init; }

    public required ReportSystem System { get; init; }

    public required ReportProcessor Processor { get; init; }

    public required ReportMemory Memory { get; init; }

    public required IReadOnlyList<ReportGpu> GraphicsCards { get; init; }

    public required IReadOnlyList<ReportDisk> Disks { get; init; }

    public required IReadOnlyList<ReportVolume> Volumes { get; init; }

    public required IReadOnlyList<ReportProcess> Programs { get; init; }

    public required IReadOnlyList<ReportStartupEntry>? Startup { get; init; }

    public required bool IncludesDeepData { get; init; }

    public required IReadOnlyList<string> Unavailable { get; init; }
}

internal sealed record ReportVerdict(
    OverallState State,
    string Headline,
    string Summary,
    bool MainCauseIsHardware,
    IReadOnlyList<ReportFinding> Findings);

internal sealed record ReportFinding(
    string Id,
    Impact Impact,
    FindingKind Kind,
    string Title,
    string Explanation,
    string? Recommendation,
    IReadOnlyList<string> Evidence);

internal sealed record ReportSystem(
    string? Name,
    string? DisplayVersion,
    int? Build,
    int? Revision,
    bool? Is64Bit,
    long? UptimeSeconds,
    bool? FastStartupEnabled,
    bool? RebootPending,
    bool? IsLaptop,
    string? PowerPlan);

internal sealed record ReportProcessor(
    string? Name,
    int? PhysicalCores,
    int? LogicalCores,
    int? MaxMegahertz,
    double? Load,
    int? TemperatureCelsius);

internal sealed record ReportMemory(
    long? TotalBytes,
    long? AvailableBytes,
    long? CommitUsedBytes,
    long? CommitLimitBytes,
    int? SpeedMegahertz,
    string? Type,
    int? ModuleCount,
    int? SlotCount);

internal sealed record ReportGpu(string Name, long? DedicatedMemoryBytes, string? DriverVersion, DateOnly? DriverDate);

internal sealed record ReportDisk(
    int Number,
    string? Model,
    MediaKind Media,
    BusKind Bus,
    long? SizeBytes,
    bool? IsRemovable,
    IReadOnlyList<string> DriveLetters,
    HealthState Health,
    bool? PredictsFailure,
    int? TemperatureCelsius,
    int? WearPercent,
    int? SparePercent,
    long? PowerOnHours,
    long? ReallocatedSectors,
    long? PendingSectors,
    long? UncorrectableErrors);

/// <param name="Drive">« C: », ou <c>null</c> si le volume est monté dans un dossier (ce serait un emplacement).</param>
internal sealed record ReportVolume(
    string? Drive,
    string? FileSystem,
    VolumeKind Kind,
    bool IsSystem,
    long? TotalBytes,
    long? FreeBytes,
    IReadOnlyList<int> DiskNumbers);

internal sealed record ReportProcess(string Name, int InstanceCount, double? CpuLoad, long? MemoryBytes, long? DiskBytesPerSecond);

internal sealed record ReportStartupEntry(string Name, string? Publisher, StartupSource Source, bool IsEnabled, bool? TargetMissing, bool IsProtected);
