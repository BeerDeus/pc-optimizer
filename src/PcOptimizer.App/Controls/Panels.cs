using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.App.Controls;

/// <summary>Bandeau de message : <see cref="Control.DataContext"/> n'est pas utilisé, tout vient de <see cref="Message"/>.</summary>
public sealed class Notice : Control
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(NoticeViewModel), typeof(Notice), new PropertyMetadata(null));

    static Notice() => IsTabStopProperty.OverrideMetadata(typeof(Notice), new FrameworkPropertyMetadata(false));

    /// <summary><c>null</c> = le bandeau n'est pas affiché.</summary>
    public NoticeViewModel? Message
    {
        get => (NoticeViewModel?)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, () => string.Empty);
}

/// <summary>Conclusion du diagnostic : impact, explication, recommandation, mesures repliées, bouton vers l'écran utile.</summary>
public sealed class FindingCard : Control
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(FindingItem), typeof(FindingCard), new PropertyMetadata(null));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(
        nameof(OpenCommand), typeof(ICommand), typeof(FindingCard), new PropertyMetadata(null));

    static FindingCard() => IsTabStopProperty.OverrideMetadata(typeof(FindingCard), new FrameworkPropertyMetadata(false));

    public FindingItem? Item
    {
        get => (FindingItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    /// <summary>Reçoit <see cref="Item"/> en paramètre.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new GroupAutomationPeer(this, () => Item?.Finding.Title ?? string.Empty);
}

/// <summary>Avancement : étape en clair, barre réelle, élément en cours, bouton Annuler toujours actif.</summary>
[TemplatePart(Name = CancelPart, Type = typeof(Button))]
public sealed class ProgressPanel : Control
{
    private const string CancelPart = "PART_Cancel";

    public static readonly DependencyProperty OperationProperty = DependencyProperty.Register(
        nameof(Operation), typeof(OperationHost), typeof(ProgressPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty CancelLabelProperty = DependencyProperty.Register(
        nameof(CancelLabel), typeof(string), typeof(ProgressPanel), new PropertyMetadata("Annuler"));

    static ProgressPanel() => IsTabStopProperty.OverrideMetadata(typeof(ProgressPanel), new FrameworkPropertyMetadata(false));

    public OperationHost? Operation
    {
        get => (OperationHost?)GetValue(OperationProperty);
        set => SetValue(OperationProperty, value);
    }

    /// <summary>« Annuler » pour une lecture ; « Arrêter » pour une action, dont le début est déjà fait.</summary>
    public string CancelLabel
    {
        get => (string)GetValue(CancelLabelProperty);
        set => SetValue(CancelLabelProperty, value);
    }

    public bool FocusCancel()
    {
        ApplyTemplate();
        return GetTemplateChild(CancelPart) is Button button && button.Focus();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, () => Operation?.Title ?? string.Empty);
}

/// <summary>Écran vide : une phrase qui explique et, au besoin, l'action pour le remplir.</summary>
public sealed class EmptyState : Control
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty ActionLabelProperty = DependencyProperty.Register(
        nameof(ActionLabel), typeof(string), typeof(EmptyState), new PropertyMetadata(null));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(EmptyState), new PropertyMetadata(null));

    static EmptyState() => IsTabStopProperty.OverrideMetadata(typeof(EmptyState), new FrameworkPropertyMetadata(false));

    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary><c>null</c> si le bouton principal de l'en-tête suffit.</summary>
    public string? ActionLabel
    {
        get => (string?)GetValue(ActionLabelProperty);
        set => SetValue(ActionLabelProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, () => Title ?? string.Empty);
}

/// <summary>
/// Contenu situé derrière un récapitulatif modal. Quand il est bloqué, il sort de l'ordre de tabulation, ignore la souris
/// et disparaît pour les lecteurs d'écran, sans changer d'aspect.
/// </summary>
public sealed class BackgroundArea : ContentControl
{
    public static readonly DependencyProperty IsBlockedProperty = DependencyProperty.Register(
        nameof(IsBlocked), typeof(bool), typeof(BackgroundArea), new PropertyMetadata(false, OnIsBlockedChanged));

    static BackgroundArea()
    {
        FocusableProperty.OverrideMetadata(typeof(BackgroundArea), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(BackgroundArea), new FrameworkPropertyMetadata(false));
    }

    public bool IsBlocked
    {
        get => (bool)GetValue(IsBlockedProperty);
        set => SetValue(IsBlockedProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new BackgroundAreaPeer(this);

    private static void OnIsBlockedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var area = (BackgroundArea)d;
        var blocked = (bool)e.NewValue;
        area.IsHitTestVisible = !blocked;
        KeyboardNavigation.SetTabNavigation(area, blocked ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        UIElementAutomationPeer.FromElement(area)?.InvalidatePeer();
    }

    private sealed class BackgroundAreaPeer(BackgroundArea owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;

        protected override bool IsControlElementCore() => false;

        protected override List<AutomationPeer>? GetChildrenCore() => ((BackgroundArea)Owner).IsBlocked ? null : base.GetChildrenCore();
    }
}

/// <summary>Empile les écrans et place le dernier (Paramètres) en bas, à l'écart des autres.</summary>
public sealed class NavigationPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var (width, height) = (0d, 0d);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }

        return new Size(width, double.IsInfinity(availableSize.Height) ? height : Math.Max(height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0d;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            if (i == InternalChildren.Count - 1 && i > 0)
            {
                y = Math.Max(y, finalSize.Height - child.DesiredSize.Height);
            }

            child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }

        return finalSize;
    }
}

internal sealed class GroupAutomationPeer(FrameworkElement owner, Func<string> name) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override string GetNameCore() => name();
}
