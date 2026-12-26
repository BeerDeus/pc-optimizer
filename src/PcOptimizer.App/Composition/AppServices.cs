using PcOptimizer.App.Services;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Core.Settings;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.App.Composition;

/// <summary>
/// Racine de composition : la seule classe de l'interface qui connaît les implémentations.
/// Les ViewModels ne reçoivent que des interfaces.
/// </summary>
public sealed partial class AppServices
{
    public required ILocalLog Log { get; init; }

    public required ISettingsStore Settings { get; init; }

    public required IHistoryStore History { get; init; }

    public required IStorageInventory Storage { get; init; }

    public required IDiagnosticCollector DiagnosticCollector { get; init; }

    public required IVerdictEngine VerdictEngine { get; init; }

    public required IReportExporter ReportExporter { get; init; }

    public required IPriorityActionProvider PriorityActions { get; init; }

    public required IElevatedClient Elevated { get; init; }

    public required IDiskScanner DiskScanner { get; init; }

    public required IDuplicateFinder DuplicateFinder { get; init; }

    public required ICleanupService Cleanup { get; init; }

    public required IHibernationService Hibernation { get; init; }

    public required IMoveService Moves { get; init; }

    public required IGameDetector Games { get; init; }

    public required IStartupService Startup { get; init; }

    public required IStartupIssues StartupIssues { get; init; }

    public required IUndoService Undo { get; init; }

    public required IBeforeAfterReport BeforeAfter { get; init; }

    /// <summary>Emplacements lus une fois : disque de Windows, dossiers à signaler comme système.</summary>
    public required ISystemLocationsProvider Locations { get; init; }

    public required IShellOpener ShellOpener { get; init; }

    public required ISystemAppearance Appearance { get; init; }

    public required ILocationOpener LocationOpener { get; init; }

    public required IFileDialogs FileDialogs { get; init; }
}
