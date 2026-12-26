using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Texte lu par les lecteurs d'écran même à l'intérieur d'un ControlTemplate. WPF y masque les TextBlock ordinaires,
/// supposant que le contrôle porte déjà ce texte dans son nom, ce qui est faux pour nos bandeaux, cartes et récapitulatifs.
/// </summary>
public sealed class ReadableText : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(TextBlock owner) : TextBlockAutomationPeer(owner)
    {
        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
