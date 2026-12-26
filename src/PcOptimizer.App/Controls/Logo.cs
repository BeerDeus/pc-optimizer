using System.Windows;
using System.Windows.Media;

namespace PcOptimizer.App.Controls;

/// <summary>Logo : un disque vu en plan dont un quart est détaché. Même tracé que outils/icone.py, qui produit l'icône.</summary>
public sealed class Logo : FrameworkElement
{
    private const double GridSize = 32;

    private static readonly Geometry Body = Frozen("M14.5,4.5 A13,13 0 1 0 27.5,17.5 H19 A4.5,4.5 0 1 1 14.5,13 Z");
    private static readonly Geometry Quarter = Frozen("M18,1.5 A12.5,12.5 0 0 1 30.5,14 H22.4 A4.4,4.4 0 0 0 18,9.6 Z");

    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(
        nameof(Brush), typeof(Brush), typeof(Logo), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Brush
    {
        get => (Brush?)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(GridSize, availableSize.Width), Math.Min(GridSize, availableSize.Height));

    protected override void OnRender(DrawingContext drawingContext)
    {
        var scale = Math.Min(RenderSize.Width, RenderSize.Height) / GridSize;
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(Brush, null, Body);
        drawingContext.PushOpacity(0.6);
        drawingContext.DrawGeometry(Brush, null, Quarter);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private static Geometry Frozen(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
