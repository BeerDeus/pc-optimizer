using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Diagnostics;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.Windows.Elevation;

/// <summary>Gestionnaires du processus administrateur qui ne relèvent pas du nettoyage.</summary>
public static class WorkerHandlers
{
    public static IEnumerable<IElevatedRequestHandler> CreateOthers()
    {
        // La protection est réévaluée ici : le contrôle fait par l'application ne vaut rien si le canal est détourné.
        var inventory = WindowsStartupInventory.ForMachine(StartupProtection.FindReason);
        return
        [
            new SetMachineStartupEntryHandler(inventory, new WindowsStartupWriter(inventory)),
            new DeepDiagnosticsHandler(new DeepDiagnosticsReader()),
        ];
    }
}
