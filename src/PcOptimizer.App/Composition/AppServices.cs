using PcOptimizer.App.Services;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Settings;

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

    public required ISystemAppearance Appearance { get; init; }

    public required ILocationOpener LocationOpener { get; init; }

    public required IFileDialogs FileDialogs { get; init; }
}
