using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Startup;
using PcOptimizer.Tests.Core.Cleaning;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.App.Support;

/// <summary>
/// Vrais services de nettoyage et de démarrage, posés sur un disque et un registre en mémoire : les captures montrent
/// les phrases que l'utilisateur lira, et non des phrases écrites pour l'occasion.
/// </summary>
internal sealed class RealServices
{
    private const long Mo = 1024L * 1024;
    private const string Local = @"C:\Users\Camille\AppData\Local";

    private readonly FakeCleanupFileSystem _files = new();
    private readonly FakeElevatedClient _elevated = new();

    public RealServices(FakeServices services)
    {
        var locations = new FakeLocations { Locations = FakePcs.Locations };
        var time = new Core.Cleaning.FixedTime(FakeCleanupFileSystem.Now);
        var bin = new FakeRecycleBin { Content = { [@"C:\"] = (1126 * Mo, 48) } };
        Fill(_files);
        _elevated.Answer = Answer;
        Cleanup = new CleanupService(new CleanupServices
        {
            Engine = new CleanupEngine(_files, new PathGuard(locations, new FakeResolver()), locations, time, () => TimeSpan.FromHours(5)),
            Files = _files,
            Locations = locations,
            Programs = new FakePrograms { Running = { "chrome" } },
            RecycleBin = bin,
            Updates = new FakeUpdates(),
            Storage = services,
            Elevated = _elevated,
            History = services.History,
            Time = time,
        });
        Hibernation = new HibernationService(new FakeHibernation { Status = new HibernationStatus(true, 1640 * Mo, true) }, _elevated, services.History);
        Startup = new StartupService(new Inventory(services.Startup), new RefusedWriter(), _elevated, services.History);
    }

    public ICleanupService Cleanup { get; }

    public IHibernationService Hibernation { get; }

    public IStartupService Startup { get; }

    /// <summary>L'utilisateur refuse la fenêtre d'accord administrateur, après la mesure.</summary>
    public bool Declines { get; set; }

    /// <summary>Suspend la suppression en cours, pour capturer l'avancement.</summary>
    public ManualResetEventSlim? DeletionGate
    {
        set => _files.BeforeOpen = _ => value?.Wait(TimeSpan.FromSeconds(30));
    }

    private static void Fill(FakeCleanupFileSystem files)
    {
        files.File(Local + @"\Temp\installation-pilote-imprimante.msi", 512 * Mo);
        files.File(Local + @"\Temp\video-export.tmp", 318 * Mo);
        files.File(Local + @"\Temp\Rapport\brouillon.tmp", 1116 * Mo);
        files.File(Local + @"\Temp\verrou.tmp", 2 * Mo).IsLocked = true;
        files.File(Local + @"\Google\Chrome\User Data\Default\Cache\f_1", 800 * Mo);
        files.File(Local + @"\Microsoft\Edge\User Data\Default\Cache\f_1", 510 * Mo);
        files.File(Local + @"\Microsoft\Windows\Explorer\thumbcache_256.db", 96 * Mo);
        files.File(@"C:\Windows\SoftwareDistribution\Download\mise-a-jour.cab", 640 * Mo);
        files.Folder(@"C:\Windows\Temp").IsDenied = true;
        files.Folder(@"C:\Windows.old");
    }

    private ElevatedResponse Answer(ElevatedRequest request) => request switch
    {
        AnalyzeSystemCleanupRequest => new ElevatedResponse
        {
            Status = ElevatedStatus.Succeeded,
            CategoryMeasurements = new Dictionary<CleanupCategoryId, CategoryMeasurement>
            {
                [CleanupCategoryId.WindowsTemp] = new() { Bytes = 380 * Mo, Files = 1204 },
                [CleanupCategoryId.WindowsUpdateCache] = new() { Bytes = 640 * Mo, Files = 312 },
                [CleanupCategoryId.WindowsOld] = new() { Bytes = 16_384 * Mo, Files = 98_412, PersonalFileCount = 214, PersonalFileBytes = 3072 * Mo },
                [CleanupCategoryId.ComponentStore] = new() { Bytes = 2048 * Mo },
            },
        },
        _ when Declines => new ElevatedResponse { Status = ElevatedStatus.Declined },
        _ => new ElevatedResponse { Status = ElevatedStatus.Succeeded, FreedBytes = 380 * Mo, ProcessedCount = 1204, IsVerified = true },
    };

    private sealed class Inventory(FakeStartup startup) : IStartupInventory
    {
        public Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken) => startup.ListAsync(cancellationToken);
    }

    private sealed class RefusedWriter : IStartupWriter
    {
        public void SetEnabled(StartupEntry entry, bool enabled) => throw new InvalidOperationException("Aucune écriture dans les captures.");
    }
}
