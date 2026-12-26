using System.IO;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Core.Settings;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Cleaning;
using PcOptimizer.Windows.Common;
using PcOptimizer.Windows.Desktop;
using PcOptimizer.Windows.Diagnostics;
using PcOptimizer.Windows.Elevation;
using PcOptimizer.Windows.Moving;
using PcOptimizer.Windows.Safety;
using PcOptimizer.Windows.Scanning;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.App.Composition;

public sealed partial class AppServices
{
    /// <summary>Créé avant le reste, pour garder une trace si la suite échoue.</summary>
    public static ILocalLog CreateLog() =>
        new LocalLog(Path.Join(new WindowsSystemLocations().Get().AppDataDirectory, "journaux"));

    public static AppServices CreateDefault(ILocalLog? log = null)
    {
        var locations = new WindowsSystemLocations();
        log ??= CreateLog();
        var domain = CreateDomain(locations);
        return new AppServices
        {
            Log = log,
            Settings = domain.Settings,
            History = domain.History,
            Storage = domain.Storage,
            DiagnosticCollector = domain.DiagnosticCollector,
            VerdictEngine = domain.VerdictEngine,
            ReportExporter = domain.ReportExporter,
            PriorityActions = domain.PriorityActions,
            Elevated = domain.Elevated,
            DiskScanner = domain.DiskScanner,
            DuplicateFinder = domain.DuplicateFinder,
            Cleanup = domain.Cleanup,
            Hibernation = domain.Hibernation,
            Moves = domain.Moves,
            Games = domain.Games,
            Startup = domain.Startup,
            StartupIssues = domain.StartupIssues,
            Undo = domain.Undo,
            BeforeAfter = domain.BeforeAfter,
            Locations = locations,
            ShellOpener = new WindowsShellOpener(),
            Appearance = new WindowsAppearance(),
            LocationOpener = new WindowsLocationOpener(locations),
            FileDialogs = new WpfFileDialogs(),
        };
    }

    /// <summary>Seul endroit qui construit les services des autres domaines.</summary>
    private static DomainServices CreateDomain(ISystemLocationsProvider locations)
    {
        var places = locations.Get();
        var storage = new WindowsStorageInventory();
        var startup = new WindowsStartupInventory(StartupProtection.FindReason);
        var files = new WindowsSafeFileReader();
        var scrubber = new PersonalDataScrubber(Environment.UserName, Environment.MachineName, [places.UserProfile]);
        var history = new JsonLinesHistoryStore(Path.Join(places.AppDataDirectory, "historique.jsonl"));
        var elevated = new ElevatedClient();
        var resolver = new WindowsPathResolver();
        var guard = new PathGuard(locations, resolver);
        var oneDrive = new WindowsOneDriveDetector(resolver);
        var games = new GameDetector(locations);
        var cleanupFiles = new WindowsCleanupFileSystem();
        var hibernation = new HibernationService(new WindowsHibernation(locations), elevated, history);
        var moves = new MoveService(new MoveDependencies
        {
            Guard = guard,
            Resolver = resolver,
            Files = new WindowsMoveFileSystem(),
            Journals = new FileMoveJournalStorage(Path.Join(places.AppDataDirectory, "journal")),
            KnownFolders = new WindowsKnownFolderService(locations, oneDrive),
            OneDrive = oneDrive,
            Games = games,
            Storage = storage,
            FileUsers = new WindowsFileUserInspector(),
            History = history,
        });
        var startupIssues = new StartupInventoryWithIssues(startup);
        var startupService = new StartupService(startupIssues, new WindowsStartupWriter(startup), elevated, history);
        return new DomainServices(
            new JsonSettingsStore(Path.Join(places.AppDataDirectory, "reglages.json")),
            history,
            storage,
            new WindowsDiagnosticCollector(storage, startup),
            new VerdictEngine(),
            new ReportExporter(scrubber),
            new CorePriorityActionProvider(),
            elevated,
            new DiskScanner(new WindowsDirectoryEnumerator()),
            new DuplicateFinder(files, files, new FileAdvisor(locations).IsExcludedFromDuplicates),
            new CleanupService(new CleanupServices
            {
                Engine = new CleanupEngine(cleanupFiles, guard, locations),
                Files = cleanupFiles,
                Locations = locations,
                Programs = new WindowsRunningPrograms(),
                RecycleBin = new WindowsRecycleBin(),
                Updates = new WindowsUpdateActivity(),
                Storage = storage,
                Elevated = elevated,
                History = history,
            }),
            hibernation,
            moves,
            games,
            startupService,
            startupIssues,
            new UndoService(history, startupService, hibernation, moves),
            new BeforeAfterReport(scrubber));
    }

    private sealed record DomainServices(
        ISettingsStore Settings,
        IHistoryStore History,
        IStorageInventory Storage,
        IDiagnosticCollector DiagnosticCollector,
        IVerdictEngine VerdictEngine,
        IReportExporter ReportExporter,
        IPriorityActionProvider PriorityActions,
        IElevatedClient Elevated,
        IDiskScanner DiskScanner,
        IDuplicateFinder DuplicateFinder,
        ICleanupService Cleanup,
        IHibernationService Hibernation,
        IMoveService Moves,
        IGameDetector Games,
        IStartupService Startup,
        IStartupIssues StartupIssues,
        IUndoService Undo,
        IBeforeAfterReport BeforeAfter);
}
