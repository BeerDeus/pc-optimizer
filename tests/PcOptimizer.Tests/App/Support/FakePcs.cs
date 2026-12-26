using PcOptimizer.App.Services;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.App.Support;

internal sealed record FakePc(DiagnosticSnapshot Snapshot, Verdict Verdict, IReadOnlyList<SuggestedAction> Actions);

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
    public static FakePc SlowAndFull { get; } = new(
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
        },
        new Verdict
        {
            State = OverallState.NeedsAttention,
            Headline = "3 points à regarder",
            Summary = "Votre PC est lent surtout parce que Windows est installé sur un disque dur classique, presque plein.",
            MainCauseIsHardware = true,
            Findings =
            [
                new Finding
                {
                    Id = "disk.system.hdd",
                    Impact = Impact.High,
                    Kind = FindingKind.Hardware,
                    Title = "Windows est installé sur un disque dur classique",
                    Explanation = "Ce type de disque met 10 à 50 fois plus de temps qu'un SSD à ouvrir les petits fichiers dont Windows a besoin en permanence. C'est la première cause des lenteurs au démarrage et à l'ouverture des programmes.",
                    Recommendation = "Faire remplacer ce disque par un SSD. C'est la seule amélioration vraiment sensible sur ce PC.",
                    Evidence = ["Modèle : TOSHIBA MQ01ABD100", "Type annoncé par Windows : disque dur (HDD)"],
                },
                new Finding
                {
                    Id = "disk.system.low",
                    Impact = Impact.High,
                    Kind = FindingKind.Storage,
                    Title = "Le disque C: est presque plein",
                    Explanation = "Il reste 18 Go sur 465 Go. Windows manque de place pour ses mises à jour et ses fichiers de travail.",
                    Recommendation = "Supprimer les fichiers temporaires, puis déplacer vos vidéos et vos photos sur D:, qui a encore de la place.",
                    Evidence = ["Espace libre : 3,9 %", "Seuil d'alerte : 5 %"],
                    Screen = SuggestedScreen.Cleanup,
                },
                new Finding
                {
                    Id = "memory.low",
                    Impact = Impact.Medium,
                    Kind = FindingKind.Hardware,
                    Title = "La mémoire est presque entièrement utilisée",
                    Explanation = "Le PC a 4 Go de mémoire, dont 90 % utilisés pendant l'analyse. Il se sert alors du disque, beaucoup plus lent.",
                    Recommendation = "Fermer les onglets et programmes inutilisés. Un emplacement mémoire est libre : une barrette peut être ajoutée.",
                    Evidence = ["Mémoire disponible : 420 Mo", "1 barrette sur 2 emplacements"],
                },
                new Finding
                {
                    Id = "os.reboot",
                    Impact = Impact.Low,
                    Kind = FindingKind.System,
                    Title = "Windows n'a pas redémarré depuis 23 jours",
                    Explanation = "Une mise à jour attend un redémarrage pour se terminer.",
                    Recommendation = "Choisir « Redémarrer » dans le menu Démarrer, et non « Arrêter ».",
                },
            ],
        },
        [
            new("Libérer de la place sur C:", "Le disque est presque plein, ce qui gêne Windows et ses mises à jour.", "environ 4,1 Go", SuggestedScreen.Cleanup),
            new("Déplacer vos vidéos vers D:", "Votre dossier Vidéos est sur C:, alors que D: a encore 287 Go libres.", "gain à mesurer", SuggestedScreen.Move),
            new("Prévoir un SSD", "Aucun nettoyage ne rendra ce disque plus rapide. Un SSD changerait nettement l'usage de ce PC.", null, SuggestedScreen.Diagnostic),
        ]);

    /// <summary>PC récent sans problème.</summary>
    public static FakePc Healthy { get; } = new(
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
                new PhysicalDisk { Number = 0, Model = "Samsung SSD 980 PRO 1TB", Media = MediaKind.Ssd, Bus = BusKind.Nvme, SizeBytes = 932 * Go, DriveLetters = ["C:"], Health = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 38, WearPercent = 4, PowerOnHours = 2310 } },
                new PhysicalDisk { Number = 1, Model = "WDC WD20EZBX", Media = MediaKind.Hdd, Bus = BusKind.Sata, SizeBytes = 1863 * Go, DriveLetters = ["D:"], Health = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 33, PowerOnHours = 5120 } },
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
        },
        new Verdict
        {
            State = OverallState.Good,
            Headline = "Votre PC va bien",
            Summary = "Disque rapide et en bon état, assez de place et de mémoire. Rien d'urgent à faire.",
            Findings =
            [
                new Finding
                {
                    Id = "volume.low.E",
                    Impact = Impact.Info,
                    Kind = FindingKind.Storage,
                    Title = "La clé USB E: se remplit",
                    Explanation = "Il reste 6 Go sur 57 Go. Cela ne ralentit pas le PC.",
                },
            ],
        },
        [new("Faire de la place sur la clé USB E:", "Il reste 6 Go. Rien d'urgent.", null, SuggestedScreen.None)]);

    /// <summary>Disque de données qui annonce une panne, beaucoup de mesures illisibles.</summary>
    public static FakePc FailingDisk { get; } = new(
        new DiagnosticSnapshot
        {
            TakenAt = Now,
            Os = new OsInfo { Name = "Windows 11 Professionnel", DisplayVersion = "23H2", Build = 22631 },
            Cpu = new CpuInfo { Name = "Intel Core i5-10400", PhysicalCores = 6, LogicalCores = 12 },
            Memory = new MemoryInfo { TotalBytes = 16 * Go, AvailableBytes = 7 * Go },
            Disks =
            [
                new PhysicalDisk { Number = 0, Model = "CT500P2SSD8", Media = MediaKind.Ssd, Bus = BusKind.Nvme, SizeBytes = 466 * Go, DriveLetters = ["C:"], Health = new DiskHealth { State = HealthState.Healthy } },
                new PhysicalDisk
                {
                    Number = 1,
                    Model = "ST2000DM001-1ER164",
                    Media = MediaKind.Hdd,
                    Bus = BusKind.Sata,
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
        },
        new Verdict
        {
            State = OverallState.Urgent,
            Headline = "Un disque va tomber en panne",
            Summary = "Le disque qui contient D: et F: annonce lui-même une panne prochaine. Sauvegardez vos fichiers avant toute autre chose.",
            MainCauseIsHardware = true,
            Findings =
            [
                new Finding
                {
                    Id = "disk.failing.1",
                    Impact = Impact.Critical,
                    Kind = FindingKind.Hardware,
                    Title = "Le disque ST2000DM001 annonce une panne",
                    Explanation = "Ce disque contient D: et F:. Il a déjà remplacé 1 432 zones abîmées et 88 autres sont illisibles. Il peut s'arrêter demain ou dans quelques mois, sans autre avertissement.",
                    Recommendation = "Copier vos fichiers importants sur un autre support dès maintenant, puis faire remplacer ce disque. Le nettoyage et le déplacement sont bloqués sur ce disque pour ne pas l'user davantage.",
                    Evidence = ["Panne annoncée par le disque (SMART) : oui", "Zones remplacées : 1 432", "Zones en attente : 88", "Température : 52 °C"],
                },
                new Finding
                {
                    Id = "disk.system.low",
                    Impact = Impact.Medium,
                    Kind = FindingKind.Storage,
                    Title = "Il reste peu de place sur C:",
                    Explanation = "Il reste 52 Go sur 465 Go.",
                    Recommendation = "Regarder ce qui prend de la place, une fois vos fichiers sauvegardés.",
                    Screen = SuggestedScreen.DiskSpace,
                },
            ],
        },
        [
            new("Sauvegarder vos fichiers de D: et F:", "Copiez-les sur un disque externe ou une clé USB avant toute autre chose.", null, SuggestedScreen.Diagnostic),
            new("Faire remplacer le disque en panne", "Aucun logiciel ne peut le réparer.", null, SuggestedScreen.None),
        ]);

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
