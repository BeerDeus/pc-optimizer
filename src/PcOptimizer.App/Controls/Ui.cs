using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PcOptimizer.App.Controls;

/// <summary>Propriétés attachées partagées par les styles et les vues.</summary>
public static class Ui
{
    /// <summary>Icône affichée avant le texte d'un bouton.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(Ui), new PropertyMetadata(null));

    /// <summary>Fond de survol d'un bouton, choisi par son style.</summary>
    public static readonly DependencyProperty HoverBrushProperty = DependencyProperty.RegisterAttached(
        "HoverBrush", typeof(Brush), typeof(Ui), new PropertyMetadata(null));

    /// <summary>Texte annoncé par les lecteurs d'écran à chaque changement.</summary>
    public static readonly DependencyProperty LiveTextProperty = DependencyProperty.RegisterAttached(
        "LiveText", typeof(string), typeof(Ui), new PropertyMetadata(null, OnLiveTextChanged));

    /// <summary>
    /// Rend la molette à la page quand la liste survolée n'a plus rien à faire défiler dans ce sens :
    /// sans cela, la liste l'absorbe et la page semble bloquée.
    /// </summary>
    public static readonly DependencyProperty PassWheelToParentProperty = DependencyProperty.RegisterAttached(
        "PassWheelToParent", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnPassWheelToParentChanged));

    public static string? GetIcon(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(IconProperty);
    }

    public static void SetIcon(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IconProperty, value);
    }

    public static Brush? GetHoverBrush(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (Brush?)element.GetValue(HoverBrushProperty);
    }

    public static void SetHoverBrush(DependencyObject element, Brush? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(HoverBrushProperty, value);
    }

    public static string? GetLiveText(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(LiveTextProperty);
    }

    public static void SetLiveText(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(LiveTextProperty, value);
    }

    public static bool GetPassWheelToParent(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(PassWheelToParentProperty);
    }

    public static void SetPassWheelToParent(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(PassWheelToParentProperty, value);
    }

    private static void OnLiveTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock text)
        {
            text.Text = e.NewValue as string ?? string.Empty;
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
    }

    private static void OnPassWheelToParentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.PreviewMouseWheel -= PassWheel;
        if ((bool)e.NewValue)
        {
            element.PreviewMouseWheel += PassWheel;
        }
    }

    private static bool CanScroll(DependencyObject element, int delta)
    {
        var scroller = element as ScrollViewer;
        for (var current = element; scroller is null && VisualTreeHelper.GetChildrenCount(current) > 0;)
        {
            current = VisualTreeHelper.GetChild(current, 0);
            scroller = current as ScrollViewer;
        }

        return scroller is { ScrollableHeight: > 0 }
            && (delta > 0 ? scroller.VerticalOffset > 0 : scroller.VerticalOffset < scroller.ScrollableHeight);
    }

    private static void PassWheel(object sender, MouseWheelEventArgs e)
    {
        if (!e.Handled && sender is FrameworkElement { Parent: var logical } element && !CanScroll(element, e.Delta)
            && (logical ?? VisualTreeHelper.GetParent(element)) is UIElement parent)
        {
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }
    }
}
