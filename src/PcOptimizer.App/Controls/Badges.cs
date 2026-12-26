using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Controls;

/// <summary>Pastille : icône, texte et couleur. Jamais la couleur seule.</summary>
public class Badge : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(Badge), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(BadgeTone), typeof(Badge), new PropertyMetadata(BadgeTone.Neutral));

    static Badge()
    {
        FocusableProperty.OverrideMetadata(typeof(Badge), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Badge), new FrameworkPropertyMetadata(false));
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public BadgeTone Tone
    {
        get => (BadgeTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TextOnlyAutomationPeer(this, () => Text);
}

public sealed class RiskBadge : Badge
{
    public static readonly DependencyProperty RiskProperty = DependencyProperty.Register(
        nameof(Risk), typeof(RiskLevel), typeof(RiskBadge), new PropertyMetadata(RiskLevel.None, (d, _) => ((RiskBadge)d).Update()));

    public RiskBadge() => Update();

    public RiskLevel Risk
    {
        get => (RiskLevel)GetValue(RiskProperty);
        set => SetValue(RiskProperty, value);
    }

    private void Update()
    {
        var (text, tone) = Risk switch
        {
            RiskLevel.None => ("Sans risque", BadgeTone.Good),
            RiskLevel.Low => ("Risque faible", BadgeTone.Information),
            RiskLevel.Medium => ("À lire avant", BadgeTone.Attention),
            _ => ("Risque élevé", BadgeTone.Danger),
        };
        SetCurrentValue(TextProperty, text);
        SetCurrentValue(ToneProperty, tone);
    }
}

public sealed class ImpactBadge : Badge
{
    public static readonly DependencyProperty ImpactProperty = DependencyProperty.Register(
        nameof(Impact), typeof(Impact), typeof(ImpactBadge), new PropertyMetadata(Impact.Info, (d, _) => ((ImpactBadge)d).Update()));

    public ImpactBadge() => Update();

    public Impact Impact
    {
        get => (Impact)GetValue(ImpactProperty);
        set => SetValue(ImpactProperty, value);
    }

    private void Update()
    {
        var (text, tone) = Impact switch
        {
            Impact.Critical => ("Urgent", BadgeTone.Danger),
            Impact.High => ("Impact fort", BadgeTone.Attention),
            Impact.Medium => ("Impact moyen", BadgeTone.Information),
            Impact.Low => ("Impact faible", BadgeTone.Neutral),
            _ => ("Information", BadgeTone.Neutral),
        };
        SetCurrentValue(TextProperty, text);
        SetCurrentValue(ToneProperty, tone);
    }
}

/// <summary>Contrôle décoratif lu comme un seul texte : ses éléments internes ne sont pas annoncés en double.</summary>
internal sealed class TextOnlyAutomationPeer(FrameworkElement owner, Func<string> text) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override string GetNameCore() => text();

    protected override List<AutomationPeer>? GetChildrenCore() => null;
}
