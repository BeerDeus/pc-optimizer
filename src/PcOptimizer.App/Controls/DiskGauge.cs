using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Élément signature : la place d'un disque en une barre épaisse, un segment par usage, avec la taille libre en grand.
/// Peut comparer avant et après une action. Le modèle visuel est dans Themes/Components.xaml.
/// </summary>
public sealed class DiskGauge : Control
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(GaugeModel), typeof(DiskGauge), new PropertyMetadata(null, OnModelChanged));

    public static readonly DependencyProperty IsLargeProperty = DependencyProperty.Register(
        nameof(IsLarge), typeof(bool), typeof(DiskGauge), new PropertyMetadata(false));

    static DiskGauge()
    {
        FocusableProperty.OverrideMetadata(typeof(DiskGauge), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(DiskGauge), new FrameworkPropertyMetadata(false));
    }

    public GaugeModel? Model
    {
        get => (GaugeModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>Barre de 28 px au lieu de 14.</summary>
    public bool IsLarge
    {
        get => (bool)GetValue(IsLargeProperty);
        set => SetValue(IsLargeProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DiskGaugeAutomationPeer(this);

    private static void OnModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (UIElementAutomationPeer.FromElement((DiskGauge)d) is { } peer)
        {
            peer.InvalidatePeer();
        }
    }
}

/// <summary>Lue comme une seule valeur : « Disque C:, 38 Go libres sur 476 Go, peu de place ».</summary>
public sealed class DiskGaugeAutomationPeer(DiskGauge owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
{
    public bool IsReadOnly => true;

    public double LargeChange => 0;

    public double SmallChange => 0;

    public double Minimum => 0;

    public double Maximum => 100;

    /// <summary>Pourcentage occupé.</summary>
    public double Value => Model is { IsKnown: true } model
        ? Math.Clamp(100 - (100d * model.FreeBytes!.Value / model.TotalBytes!.Value), 0, 100)
        : 0;

    private GaugeModel? Model => ((DiskGauge)Owner).Model;

    public void SetValue(double value) => throw new InvalidOperationException("Cette jauge est en lecture seule.");

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.RangeValue && Model is { IsKnown: true } ? this : base.GetPattern(patternInterface);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;

    protected override string GetLocalizedControlTypeCore() => "jauge";

    protected override string GetClassNameCore() => nameof(DiskGauge);

    protected override string GetNameCore() => Model?.AccessibleText ?? string.Empty;

    protected override List<AutomationPeer>? GetChildrenCore() => null;
}
