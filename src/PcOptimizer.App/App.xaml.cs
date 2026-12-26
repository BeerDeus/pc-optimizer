using System.Windows;
using System.Windows.Threading;
using PcOptimizer.App.Composition;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App;

public partial class App : Application
{
    /// <summary>Au-delà, une erreur se répète à chaque affichage : continuer bloquerait l'utilisateur sans rien lui apprendre.</summary>
    private const int MaxErrorsPerMinute = 10;

    private readonly Queue<long> _recentErrors = new();
    private ILocalLog? _log;
    private ShellViewModel? _shell;
    private ThemeManager? _theme;

    /// <summary>Absente dans les tests : l'application n'y ouvre alors aucune fenêtre d'elle-même.</summary>
    internal SingleInstance? Instance { get; init; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Instance is null)
        {
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        if (Instance.IsOwnedByOther)
        {
            ShowFatal("PC Optimizer est déjà ouvert avec des droits administrateur. Fermez cette autre fenêtre, puis relancez l'application.", null);
            return;
        }

        try
        {
            _log = AppServices.CreateLog();
            Start(AppServices.CreateDefault(_log), Instance);
        }
        catch (Exception error)
        {
            _log?.Error("Démarrage", error);
            ShowFatal("PC Optimizer n'a pas pu démarrer. Rien n'a été modifié sur votre PC.", error);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _theme?.Dispose();
        base.OnExit(e);
    }

    private void Start(AppServices services, SingleInstance instance)
    {
        var settings = new AppSettingsService(services.Settings, services.Log);
        _theme = new ThemeManager(this, settings, services.Appearance);
        _theme.FollowWindows();
        _shell = ShellFactory.Create(services, settings);
        var window = new MainWindow { DataContext = _shell };
        MainWindow = window;
        _theme.Attach(window);
        instance.Listen(() => Dispatcher.BeginInvoke(window.BringToFront));
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error("Erreur imprévue", e.Exception);
        e.Handled = true;
        if (_shell is null || MainWindow is not PcOptimizer.App.MainWindow { IsLoaded: true } || IsRepeating())
        {
            ShowFatal("PC Optimizer doit se fermer à cause d'une erreur imprévue.", e.Exception);
            return;
        }

        _shell.ReportUnexpectedError();
    }

    /// <summary>Erreur hors de l'interface : Windows va fermer le processus, il ne reste qu'à garder une trace.</summary>
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
        {
            _log?.Error("Erreur fatale", error);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _log?.Error("Tâche de fond", e.Exception);
        e.SetObserved();
    }

    private bool IsRepeating()
    {
        var now = Environment.TickCount64;
        _recentErrors.Enqueue(now);
        while (_recentErrors.TryPeek(out var oldest) && now - oldest > 60_000)
        {
            _recentErrors.Dequeue();
        }

        return _recentErrors.Count > MaxErrorsPerMinute;
    }

    private void ShowFatal(string message, Exception? error)
    {
        if (Windows.OfType<FatalErrorWindow>().Any())
        {
            return;
        }

        var window = new FatalErrorWindow(message, error is null ? null : $"{error.GetType().Name} : {error.Message}", _log?.DirectoryPath);
        window.Closed += (_, _) => Shutdown(1);
        window.Show();
        foreach (var other in Windows.OfType<Window>().Where(w => w != window).ToList())
        {
            other.Hide();
        }
    }
}
