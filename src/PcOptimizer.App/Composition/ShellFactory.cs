using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.App.Composition;

/// <summary>Assemble les écrans à partir des services. <see cref="FeatureSet"/> décide lesquels sont visibles.</summary>
public static class ShellFactory
{
    public static ShellViewModel Create(AppServices services, AppSettingsService settings, FeatureSet? features = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        features ??= FeatureSet.Delivered;
        var log = services.Log;
        var operations = new OperationHost(log);
        var session = new DiagnosticSession(services.DiagnosticCollector, services.VerdictEngine, services.Elevated, operations);
        var shell = new ShellViewModel(features, operations, services.LocationOpener, log);
        var moveDraft = new MoveDraft();
        var saver = new ReportSaver(services.FileDialogs, services.ShellOpener, log);
        shell.Register(ScreenId.Home, () => new HomeViewModel(services.Storage, services.PriorityActions, session, shell, services.Elevated, services.Moves, log));
        shell.Register(ScreenId.Diagnostic, () => new DiagnosticViewModel(
            session, services.ReportExporter, services.Elevated, saver, shell));
        shell.Register(ScreenId.DiskSpace, () =>
        {
            var advisor = new FileAdvisor(services.Locations);
            return new DiskSpaceViewModel(
                services.DiskScanner,
                services.DuplicateFinder,
                new ScanQueries(advisor),
                advisor,
                services.Storage,
                services.ShellOpener,
                settings,
                operations,
                shell,
                moveDraft,
                log,
                services.Locations.Get());
        });
        shell.Register(ScreenId.Cleanup, () => new CleanupViewModel(
            services.Cleanup, services.Hibernation, services.Storage, shell, settings, operations, log));
        shell.Register(ScreenId.Move, () => new MoveViewModel(
            services.Moves, services.Games, services.Storage, shell, services.FileDialogs, services.ShellOpener, operations, moveDraft, log));
        shell.Register(ScreenId.Startup, () => new StartupViewModel(services.Startup, services.StartupIssues, shell, log));
        shell.Register(ScreenId.History, () => new HistoryViewModel(
            services.History, services.Undo, services.Moves, services.BeforeAfter, saver, shell, log));
        shell.Register(ScreenId.Settings, () => new SettingsViewModel(settings, features, services.LocationOpener, log));
        shell.Navigate(ScreenId.Home);
        return shell;
    }
}
