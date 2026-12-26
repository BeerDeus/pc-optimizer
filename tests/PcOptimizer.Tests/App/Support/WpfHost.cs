using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace PcOptimizer.Tests.App.Support;

/// <summary>
/// Un seul thread STA et une seule Application pour tout le processus de test : WPF n'en accepte pas deux.
/// Les tests y passent l'un après l'autre.
/// </summary>
public sealed class WpfHost
{
    private static readonly Lazy<WpfHost> Shared = new(() => new WpfHost());

    private readonly Dispatcher _dispatcher;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    private WpfHost()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                var application = new PcOptimizer.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                application.InitializeComponent();
                BindingErrors.Start();
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception e)
            {
                ready.SetException(e);
                return;
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WPF",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public static BindingErrorListener BindingErrors { get; } = new();

    /// <summary>Exécute le test sur le thread WPF et échoue si une liaison XAML est cassée.</summary>
    public static async Task RunAsync(Func<Task> test)
    {
        var host = Shared.Value;
        await host._oneAtATime.WaitAsync();
        try
        {
            BindingErrors.Clear();
            await host._dispatcher.InvokeAsync(test).Task.Unwrap();
            Assert.True(BindingErrors.Messages.Count == 0, "Liaisons XAML cassées :\n" + string.Join('\n', BindingErrors.Messages));
        }
        finally
        {
            host._oneAtATime.Release();
        }
    }

    public static Task RunAsync(Action test) => RunAsync(() =>
    {
        test();
        return Task.CompletedTask;
    });

    /// <summary>Attend que les liaisons, la mise en page et les actions différées soient terminées.</summary>
    public static async Task IdleAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            await Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
        }
    }
}

/// <summary>Récolte les erreurs de liaison que WPF n'écrit d'habitude que dans la sortie de débogage.</summary>
public sealed class BindingErrorListener : TraceListener
{
    private readonly List<string> _messages = [];
    private string _partial = string.Empty;

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_messages)
            {
                return [.. _messages];
            }
        }
    }

    public void Start()
    {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(this);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    public void Clear()
    {
        lock (_messages)
        {
            _messages.Clear();
        }
    }

    public override void Write(string? message) => _partial += message;

    public override void WriteLine(string? message)
    {
        lock (_messages)
        {
            _messages.Add(_partial + message);
            _partial = string.Empty;
        }
    }
}
