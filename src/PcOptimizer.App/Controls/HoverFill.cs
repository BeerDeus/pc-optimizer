using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace PcOptimizer.App.Controls;

/// <summary>Fond de survol qui apparaît en 80 ms. Placé dans les modèles de contrôle, sous le contenu.</summary>
public sealed class HoverFill : Border
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(HoverFill), new PropertyMetadata(false, OnIsActiveChanged));

    public HoverFill()
    {
        Opacity = 0;
        IsHitTestVisible = false;
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var fill = (HoverFill)d;
        var target = (bool)e.NewValue ? 1d : 0d;
        if (Motion.IsReduced)
        {
            fill.BeginAnimation(OpacityProperty, null);
            fill.Opacity = target;
        }
        else
        {
            fill.BeginAnimation(OpacityProperty, new DoubleAnimation(target, Motion.Hover));
        }
    }
}
