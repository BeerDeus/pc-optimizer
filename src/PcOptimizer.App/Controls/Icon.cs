using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Icône au trait de Themes/Icons.xaml, de la couleur du texte voisin. Invisible pour les lecteurs d'écran :
/// c'est le texte ou le nom accessible du contrôle qui porte le sens.
/// </summary>
public sealed class Icon : FrameworkElement
{
    private const double GridSize = 24;
    private const double Stroke = 1.6;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(Icon), new PropertyMetadata(null, OnKindChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(Icon), new FrameworkPropertyMetadata(20d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(Icon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        "Data", typeof(Geometry), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    static Icon() => IsHitTestVisibleProperty.OverrideMetadata(typeof(Icon), new UIPropertyMetadata(false));

    /// <summary>Nom sans le préfixe « Icon. » ; <c>null</c> = rien.</summary>
    public string? Kind
    {
        get => (string?)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => Kind is null ? default : new Size(Size, Size);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Kind is null || GetValue(DataProperty) is not Geometry data)
        {
            return;
        }

        var pen = new Pen(Foreground, Stroke)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        var scale = Size / GridSize;
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, data);
        drawingContext.Pop();
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var icon = (Icon)d;
        if (e.NewValue is string { Length: > 0 } kind)
        {
            icon.SetResourceReference(DataProperty, "Icon." + kind);
        }
        else
        {
            icon.ClearValue(DataProperty);
        }

        icon.InvalidateMeasure();
    }
}
