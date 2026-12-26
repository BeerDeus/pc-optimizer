using System.Runtime.CompilerServices;
using PcOptimizer.App.Composition;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.Windows.Desktop;

namespace PcOptimizer.App;

public static class Program
{
    /// <summary>
    /// Aiguillage avant toute initialisation de WPF : le processus administrateur n'a pas d'interface
    /// et ne doit charger que le strict nécessaire.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args is [ElevatedWorkerEntry.Argument, ..] ? RunWorker(args) : RunInterface();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWorker(string[] args) => ElevatedWorkerEntry.Run(args);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunInterface()
    {
        using var instance = SingleInstance.Acquire();
        if (instance.IsOwnedByOther)
        {
            ForegroundPermission.GrantToRunningInstance();
            if (instance.TryWakeOther())
            {
                return 0;
            }
        }

        var app = new App { Instance = instance };
        app.InitializeComponent();
        return app.Run();
    }
}
