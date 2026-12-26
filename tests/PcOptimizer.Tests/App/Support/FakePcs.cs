using PcOptimizer.App.Services;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Le verdict et les actions viennent des vrais services : tests et captures montrent les vrais textes.</summary>
internal sealed record FakePc(DiagnosticSnapshot Snapshot, Verdict Verdict, IReadOnlyList<SuggestedAction> Actions)
{
    public static FakePc From(DiagnosticSnapshot snapshot)
    {
        var verdict = new VerdictEngine().Evaluate(snapshot);
        return new FakePc(snapshot, verdict, new CorePriorityActionProvider().GetActions(snapshot, verdict));
    }
}

/// <summary>Trois PC inventés mais vraisemblables. Dates fixes, pour des captures reproductibles.</summary>
internal static class FakePcs
{
    private const long Mo = 1024L * 1024;
    private const long Go = 1024 * Mo;
    private static readonly DateTimeOffset Now = new(2026, 3, 14, 10, 32, 0, TimeSpan.FromHours(1));

    public static SystemLocations Locations { get; } = new()
    {
        SystemDrive = @"C:\",
        WindowsDirectory = @"C:\Windows",
        ProgramFilesDirectories = [@"C:\Program Files", @"C:\Program Files (x86)"],
        ProgramData = @"C:\ProgramData",
        UsersDirectory = @"C:\Users",
        UserProfile = @"C:\Users\Camille",
        LocalAppData = @"C:\Users\Camille\AppData\Local",
        RoamingAppData = @"C:\Users\Camille\AppData\Roaming",
        AppDataDirectory = @"C:\Users\Camille\AppData\Local\PcOptimizer",
        ExecutablePath = @"C:\Users\Camille\Downloads\PCOptimizer.exe",
    };

    /// <summary>Portable de 2016 : disque dur classique presque plein, peu de mémoire.</summary>
    public static FakePc SlowAndFull { get; } = FakePc.From(
        new DiagnosticSnapshot
        {
            TakenAt = Now,
            Os = new OsInfo
            {
                Name = "Windows 10 Famille",
                DisplayVersion = "22H2",
                Build = 19045,
                Revision = 5131,
                Is64Bit = true,
                Uptime = new TimeSpan(23, 7, 12, 0),
                FastStartupEnabled = true,
                RebootPending = true,
                IsLaptop = true,
                PowerPlan = "Utilisation normale",
            },
            Cpu = new CpuInfo { Name = "Intel Core i3-6006U @ 2.00GHz", PhysicalCores = 2, LogicalCores = 4, MaxMegahertz = 2000, Load = 0.64 },
            Memory = new MemoryInfo { TotalBytes = 4 * Go, AvailableBytes = 420 * Mo, Type = "DDR4", ModuleCount = 1, SlotCount = 2, SpeedMegahertz = 2133 },
            Gpus = [new GpuInfo { Name = "Intel HD Graphics 520", DriverVersion = "31.0.101.2111", DriverDate = new DateTimeOffset(2022, 7, 18, 0, 0, 0, TimeSpan.Zero) }],
            Disks =
            [
                new PhysicalDisk
                {
                    Number = 0,
                    Model = "TOSHIBA MQ01ABD100",
                    Media = MediaKind.Hdd,
                    Bus = BusKind.Sata,
                    IsRemovable = false,
                    SizeBytes = 932 * Go,
                    DriveLetters = ["C:", "D:"],
                    Health = new DiskHealth { State = HealthState.Warning, TemperatureCelsius = 41, PowerOnHours = 18240, ReallocatedSectors = 8 },
                },
            ],
            Volumes =
            [
                new VolumeInfo { Root = @"C:\", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 465 * Go, FreeBytes = 18 * Go, IsSystem = true, DiskNumbers = [0] },
                new VolumeInfo { Root = @"D:\", Label = "Données", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 466 * Go, FreeBytes = 287 * Go, DiskNumbers = [0] },
            ],
            Processes =
            [
                new ProcessUsage { Name = "chrome", DisplayName = "Google Chrome", InstanceCount = 14, CpuLoad = 0.21, MemoryBytes = 1340 * Mo, DiskBytesPerSecond = 2 * Mo },
                new ProcessUsage { Name = "MsMpEng", DisplayName = "Antimalware Service Executable", CpuLoad = 0.18, MemoryBytes = 212 * Mo, DiskBytesPerSecond = 11 * Mo },
                new ProcessUsage { Name = "OneDrive", DisplayName = "Microsoft OneDrive", CpuLoad = 0.04, MemoryBytes = 148 * Mo, DiskBytesPerSecond = 640 * 1024 },
                new ProcessUsage { Name = "svchost", InstanceCount = 62, CpuLoad = 0.06, MemoryBytes = 410 * Mo },
                new ProcessUsage { Name = "Spotify", DisplayName = "Spotify", InstanceCount = 5, CpuLoad = 0.02, MemoryBytes = 286 * Mo, DiskBytesPerSecond = 12 * 1024 },
            ],
            StartupEntries =
            [
                Startup("Microsoft OneDrive", "Microsoft Corporation", true),
                Startup("Spotify", "Spotify AB", true),
                Startup("Steam Client Bootstrapper", "Valve Corporation", true),
                Startup("Realtek HD Audio Universal Service", "Realtek Semiconductor", true),
                Startup("Assistant de mise à jour de l'imprimante multifonction", null, true, missing: true),
                Startup("Microsoft Teams", "Microsoft Corporation", false),
            ],
            Unavailable = ["Température du processeur", "Débit disque de certains services Windows"],
        });

    /// <summary>PC récent sans problème.</summary>
    public static FakePc Healthy { get; } = FakePc.From(
        new DiagnosticSnapshot
        {
            TakenAt = Now,
            Os = new OsInfo { Name = "Windows 11 Famille", DisplayVersion = "24H2", Build = 26100, Revision = 3476, Is64Bit = true, Uptime = new TimeSpan(9, 24, 0), FastStartupEnabled = false, RebootPending = false, PowerPlan = "Utilisation normale" },
            Cpu = new CpuInfo { Name = "AMD Ryzen 5 7600", PhysicalCores = 6, LogicalCores = 12, Load = 0.07, TemperatureCelsius = 46 },
            Memory = new MemoryInfo { TotalBytes = 32 * Go, AvailableBytes = 21 * Go, Type = "DDR5", ModuleCount = 2, SlotCount = 4 },
            Gpus =
            [
                new GpuInfo { Name = "NVIDIA GeForce RTX 4060", DedicatedMemoryBytes = 8 * Go, DriverVersion = "572.60", DriverDate = new DateTimeOffset(2026, 2, 12, 0, 0, 0, TimeSpan.Zero) },
                new GpuInfo { Name = "AMD Radeon Graphics", DedicatedMemoryBytes = 512 * Mo },
            ],
            Disks =
            [
                new PhysicalDisk { Number = 0, Model = "Samsung SSD 980 PRO 1TB", Media = MediaKind.Ssd, Bus = BusKind.Nvme, IsRemovable = false, SizeBytes = 932 * Go, DriveLetters = ["C:"], Health = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 38, WearPercent = 4, PowerOnHours = 2310 } },
                new PhysicalDisk { Number = 1, Model = "WDC WD20EZBX", Media = MediaKind.Hdd, Bus = BusKind.Sata, IsRemovable = false, SizeBytes = 1863 * Go, DriveLetters = ["D:"], Health = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 33, PowerOnHours = 5120 } },
                new PhysicalDisk { Number = 2, Model = "SanDisk Ultra", Media = MediaKind.Unknown, Bus = BusKind.Usb, SizeBytes = 57 * Go, IsRemovable = true, DriveLetters = ["E:"] },
            ],
            Volumes =
            [
                new VolumeInfo { Root = @"C:\", Label = "Système", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 930 * Go, FreeBytes = 512 * Go, IsSystem = true, DiskNumbers = [0] },
                new VolumeInfo { Root = @"D:\", Label = "Photos et vidéos", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 1863 * Go, FreeBytes = 1210 * Go, DiskNumbers = [1] },
                new VolumeInfo { Root = @"E:\", FileSystem = "exFAT", Kind = VolumeKind.Removable, TotalBytes = 57 * Go, FreeBytes = 6 * Go, DiskNumbers = [2] },
            ],
            Processes =
            [
                new ProcessUsage { Name = "firefox", DisplayName = "Firefox", InstanceCount = 9, CpuLoad = 0.03, MemoryBytes = 1820 * Mo, DiskBytesPerSecond = 80 * 1024 },
                new ProcessUsage { Name = "Discord", DisplayName = "Discord", InstanceCount = 6, CpuLoad = 0.01, MemoryBytes = 512 * Mo, DiskBytesPerSecond = 0 },
                new ProcessUsage { Name = "explorer", DisplayName = "Explorateur Windows", CpuLoad = 0.002, MemoryBytes = 178 * Mo, DiskBytesPerSecond = 0 },
            ],
            StartupEntries = [Startup("Discord", "Discord Inc.", true), Startup("Microsoft OneDrive", "Microsoft Corporation", false)],
            IncludesDeepData = true,
        });

    /// <summary>Disque de données qui annonce une panne, beaucoup de mesures illisibles.</summary>
    public static FakePc FailingDisk { get; } = FakePc.From(
        new DiagnosticSnapshot
        {
            TakenAt = Now,
            Os = new OsInfo { Name = "Windows 11 Professionnel", DisplayVersion = "23H2", Build = 22631 },
            Cpu = new CpuInfo { Name = "Intel Core i5-10400", PhysicalCores = 6, LogicalCores = 12 },
            Memory = new MemoryInfo { TotalBytes = 16 * Go, AvailableBytes = 7 * Go },
            Disks =
            [
                new PhysicalDisk { Number = 0, Model = "CT500P2SSD8", Media = MediaKind.Ssd, Bus = BusKind.Nvme, IsRemovable = false, SizeBytes = 466 * Go, DriveLetters = ["C:"], Health = new DiskHealth { State = HealthState.Healthy } },
                new PhysicalDisk
                {
                    Number = 1,
                    Model = "ST2000DM001-1ER164",
                    Media = MediaKind.Hdd,
                    Bus = BusKind.Sata,
                    IsRemovable = false,
                    SizeBytes = 1863 * Go,
                    DriveLetters = ["D:", "F:"],
                    Health = new DiskHealth { State = HealthState.Unhealthy, PredictsFailure = true, TemperatureCelsius = 52, PowerOnHours = 41870, ReallocatedSectors = 1432, PendingSectors = 88 },
                },
            ],
            Volumes =
            [
                new VolumeInfo { Root = @"C:\", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 465 * Go, FreeBytes = 52 * Go, IsSystem = true, DiskNumbers = [0] },
                new VolumeInfo { Root = @"D:\", Label = "Famille", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 1200 * Go, FreeBytes = 344 * Go, DiskNumbers = [1] },
                new VolumeInfo { Root = @"F:\", Label = "Sauvegardes et vieux dossiers du bureau", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 663 * Go, FreeBytes = 20 * Go, DiskNumbers = [1] },
            ],
            StartupEntries = null,
            Unavailable = ["Programmes ouverts", "Programmes au démarrage", "Carte graphique", "Durée depuis le dernier démarrage"],
        });

    /// <summary>Même PC, mais Windows est sur le disque en panne : toute action y est bloquée.</summary>
    public static FakePc FailingSystemDisk { get; } = FakePc.From(FailingDisk.Snapshot with
    {
        Disks = [.. FailingDisk.Snapshot.Disks.Where(d => d.Number == 1).Select(d => d with { DriveLetters = ["C:", "D:"] })],
        Volumes = [.. FailingDisk.Snapshot.Volumes.Take(2).Select(v => v with { DiskNumbers = [1] })],
    });

    private static StartupEntry Startup(string name, string? publisher, bool enabled, bool missing = false) => new()
    {
        Id = $"test|{name}",
        Name = name,
        Publisher = publisher,
        Source = StartupSource.RegistryUser,
        IsEnabled = enabled,
        TargetMissing = missing,
    };
}
