using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Desktop;

public static class ForegroundPermission
{
    /// <summary>
    /// Autorise la fenêtre déjà ouverte à passer devant. Windows ne l'accorde qu'au processus que l'utilisateur
    /// vient de lancer : c'est donc à la seconde instance de céder ce droit avant de se fermer.
    /// </summary>
    public static void GrantToRunningInstance() => _ = DesktopNative.AllowSetForegroundWindow(DesktopNative.AnyProcess);
}
