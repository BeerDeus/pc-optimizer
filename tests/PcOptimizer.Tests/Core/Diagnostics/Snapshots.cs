using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.Core.Diagnostics;

/// <summary>PC fictifs, propres aux tests.</summary>
internal static class Snapshots
{
    public const long Go = 1024L * 1024 * 1024;

    public static DateTimeOffset Now { get; } = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>PC récent sans aucun problème, toutes données connues.</summary>
    public static DiagnosticSnapshot Healthy() => new()
    {
        TakenAt = Now,
        Os = new()
        {
            Name = "Windows 11 Famille",
            DisplayVersion = "24H2",
            Build = 26100,
            Revision = 3000,
            Is64Bit = true,
            Uptime = TimeSpan.FromDays(2),
            FastStartupEnabled = true,
            RebootPending = false,
            IsLaptop = false,
            PowerPlan = "Utilisation normale",
        },
        Cpu = new() { Name = "Intel Core i5-12400", PhysicalCores = 6, LogicalCores = 12, Load = 0.08, TemperatureCelsius = 45 },
        Memory = Memory(15.8, 9),
        Gpus = [new() { Name = "NVIDIA GeForce RTX 3060", DriverVersion = "31.0.15.5222" }],
        Disks = [Ssd(0, "C:")],
        Volumes = [SystemVolume(200, 476)],
        Processes = [new() { Name = "explorer", MemoryBytes = 200_000_000, CpuLoad = 0.01 }],
        StartupEntries = StartupPrograms(4),
    };

    /// <summary>Rien n'a pu être lu.</summary>
    public static DiagnosticSnapshot Empty() => new() { TakenAt = Now };

    public static MemoryInfo Memory(double totalGo, double availableGo) =>
        new() { TotalBytes = (long)(totalGo * Go), AvailableBytes = (long)(availableGo * Go) };

    public static PhysicalDisk Ssd(int number, params string[] letters) => new()
    {
        Number = number,
        Model = "Samsung SSD 980",
        Media = MediaKind.Ssd,
        Bus = BusKind.Nvme,
        SizeBytes = 500_000_000_000,
        Health = new() { State = HealthState.Healthy, PredictsFailure = false, TemperatureCelsius = 40, WearPercent = 3 },
        DriveLetters = letters,
    };

    public static PhysicalDisk Hdd(int number, params string[] letters) => Ssd(number, letters) with
    {
        Model = "Seagate ST1000",
        Media = MediaKind.Hdd,
        Bus = BusKind.Sata,
        Health = new() { State = HealthState.Healthy, PredictsFailure = false, TemperatureCelsius = 35 },
    };

    public static VolumeInfo SystemVolume(double freeGo, double totalGo) => new()
    {
        Root = @"C:\",
        FileSystem = "NTFS",
        Kind = VolumeKind.Fixed,
        IsSystem = true,
        TotalBytes = (long)(totalGo * Go),
        FreeBytes = (long)(freeGo * Go),
        DiskNumbers = [0],
    };

    public static VolumeInfo Data(double freeGo, double totalGo, int disk = 1) =>
        SystemVolume(freeGo, totalGo) with { Root = @"D:\", IsSystem = false, DiskNumbers = [disk] };

    public static IReadOnlyList<StartupEntry> StartupPrograms(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new StartupEntry
        {
            Id = $"RegistryUser|P{i}",
            Name = $"Programme {i}",
            Source = StartupSource.RegistryUser,
            IsEnabled = true,
        })];

    public static ProcessUsage Process(string name, double memoryGo = 0.1, double? cpu = null, string? display = null) =>
        new() { Name = name, DisplayName = display, MemoryBytes = (long)(memoryGo * Go), CpuLoad = cpu };
}
