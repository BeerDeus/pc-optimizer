using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Barre dont l'avancement ne peut pas être mesuré : un segment glisse. Avec les animations réduites,
/// la barre est hachurée et immobile, pour ne pas ressembler à un avancement bloqué.
/// </summary>
public sealed class SlidingFill : FrameworkElement
{
    private const double SegmentRatio = 0.3;
    private const double HatchStep = 12;
    private static readonly Duration Cycle = new(TimeSpan.FromSeconds(1.6));

    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(
        nameof(Brush), typeof(Brush), typeof(SlidingFill), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(SlidingFill), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public SlidingFill() => IsVisibleChanged += (_, _) => UpdateAnimation();

    public Brush? Brush
    {
        get => (Brush?)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(RenderSize);
        var radius = bounds.Height / 2;
        drawingContext.PushClip(new RectangleGeometry(bounds, radius, radius));
        if (Motion.IsReduced)
        {
            var pen = new Pen(Brush, HatchStep / 3);
            for (var x = -bounds.Height; x < bounds.Width; x += HatchStep)
            {
                drawingContext.DrawLine(pen, new Point(x, bounds.Bottom), new Point(x + bounds.Height, bounds.Top));
            }
        }
        else
        {
            var width = bounds.Width * SegmentRatio;
            var x = ((double)GetValue(PhaseProperty) * (bounds.Width + width)) - width;
            drawingContext.DrawRoundedRectangle(Brush, null, new Rect(x, 0, width, bounds.Height), radius, radius);
        }

        drawingContext.Pop();
    }

    private void UpdateAnimation() => BeginAnimation(
        PhaseProperty,
        IsVisible && !Motion.IsReduced ? new DoubleAnimation(0, 1, Cycle) { RepeatBehavior = RepeatBehavior.Forever } : null);
}
