using System.IO;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Settings;
using PcOptimizer.Windows.Desktop;
using PcOptimizer.Windows.Safety;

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
        var domain = CreateDomain(locations, log);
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
            Appearance = new WindowsAppearance(),
            LocationOpener = new WindowsLocationOpener(locations),
            FileDialogs = new WpfFileDialogs(),
        };
    }

    /// <summary>
    /// Seul endroit qui construit les services des autres domaines (diagnostic, réglages, historique, processus administrateur).
    /// Tant qu'ils ne sont pas réunis dans cette branche, l'application refuse de démarrer au lieu d'afficher des données inventées.
    /// </summary>
    private static DomainServices CreateDomain(ISystemLocationsProvider locations, ILocalLog log) =>
        throw new NotSupportedException(
            $"Services de diagnostic absents de cette version ({locations.GetType().Name}, {log.GetType().Name}).");

    private sealed record DomainServices(
        ISettingsStore Settings,
        IHistoryStore History,
        IStorageInventory Storage,
        IDiagnosticCollector DiagnosticCollector,
        IVerdictEngine VerdictEngine,
        IReportExporter ReportExporter,
        IPriorityActionProvider PriorityActions,
        IElevatedClient Elevated);
}
