using System.IO;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Core.Settings;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Common;
using PcOptimizer.Windows.Desktop;
using PcOptimizer.Windows.Diagnostics;
using PcOptimizer.Windows.Elevation;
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
        return new DomainServices(
            new JsonSettingsStore(Path.Join(places.AppDataDirectory, "reglages.json")),
            new JsonLinesHistoryStore(Path.Join(places.AppDataDirectory, "historique.jsonl")),
            storage,
            new WindowsDiagnosticCollector(storage, startup),
            new VerdictEngine(),
            new ReportExporter(scrubber),
            new CorePriorityActionProvider(),
            new ElevatedClient(),
            new DiskScanner(new WindowsDirectoryEnumerator()),
            new DuplicateFinder(files, files, new FileAdvisor(locations).IsExcludedFromDuplicates));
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
        IDuplicateFinder DuplicateFinder);
}
