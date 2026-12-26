using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.App.Controls;

/// <summary>Barre segmentée de la jauge : seulement le dessin.</summary>
public sealed class GaugeBar : FrameworkElement
{
    private const double Gap = 2;
    private const double Radius = 5;

    /// <summary>Une part minuscule reste visible, sans prétendre être plus grosse que sa voisine.</summary>
    private const double MinSegmentWidth = 3;

    public static readonly DependencyProperty SegmentsProperty = Register<IReadOnlyList<GaugeSegment>?>(nameof(Segments), null);
    public static readonly DependencyProperty TotalProperty = Register<long?>(nameof(Total), null);
    public static readonly DependencyProperty LevelProperty = Register(nameof(Level), GaugeLevel.Comfortable);
    public static readonly DependencyProperty RailProperty = Register<Brush?>(nameof(Rail), null);
    public static readonly DependencyProperty UsedBrushProperty = Register<Brush?>(nameof(UsedBrush), null);

    public static readonly DependencyProperty OutlineProperty = Register<Brush?>(nameof(Outline), null);
    public static readonly DependencyProperty SeparatorProperty = Register<Brush?>(nameof(Separator), null);

    private static readonly DependencyProperty FillProperty = Register("Fill", 1d);

    private bool _hasPlayed;

    public GaugeBar()
    {
        Loaded += (_, _) => Play();
        IsVisibleChanged += (_, _) => Play();
    }

    public IReadOnlyList<GaugeSegment>? Segments
    {
        get => (IReadOnlyList<GaugeSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public long? Total
    {
        get => (long?)GetValue(TotalProperty);
        set => SetValue(TotalProperty, value);
    }

    public GaugeLevel Level
    {
        get => (GaugeLevel)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public Brush? Rail
    {
        get => (Brush?)GetValue(RailProperty);
        set => SetValue(RailProperty, value);
    }

    /// <summary>Couleur des segments « occupé », choisie par le style selon la place restante.</summary>
    public Brush? UsedBrush
    {
        get => (Brush?)GetValue(UsedBrushProperty);
        set => SetValue(UsedBrushProperty, value);
    }

    /// <summary>Contour de la barre et de chaque part : la limite avec l'espace libre ne dépend pas de la teinte.</summary>
    public Brush? Outline
    {
        get => (Brush?)GetValue(OutlineProperty);
        set => SetValue(OutlineProperty, value);
    }

    public Brush? Separator
    {
        get => (Brush?)GetValue(SeparatorProperty);
        set => SetValue(SeparatorProperty, value);
    }

    /// <summary>Largeurs des segments, espaces exclus. Leur somme ne dépasse jamais la largeur disponible.</summary>
    internal static IReadOnlyList<double> Widths(IReadOnlyList<long> bytes, long total, double available)
    {
        if (total <= 0 || available <= 0)
        {
            return [.. bytes.Select(_ => 0d)];
        }

        // Chaque segment cède la place de l'espace qui le sépare du suivant.
        var last = bytes.Count - 1;
        while (last >= 0 && bytes[last] <= 0)
        {
            last--;
        }

        var widths = bytes
            .Select((b, i) => b <= 0 ? 0 : Math.Max(MinSegmentWidth, (Math.Min(1, (double)b / total) * available) - (i == last ? 0 : Gap)))
            .ToArray();
        var gaps = Math.Max(0, widths.Count(w => w > 0) - 1) * Gap;
        if (widths.Sum() + gaps > available)
        {
            var scale = Math.Max(0, available - gaps) / widths.Sum();
            for (var i = 0; i < widths.Length; i++)
            {
                widths[i] *= scale;
            }
        }

        return widths;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(RenderSize);
        var outline = new Pen(Outline, 1);
        var frame = new Rect(0.5, 0.5, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
        drawingContext.DrawRoundedRectangle(Rail, outline, frame, Radius, Radius);
        if (Segments is not { Count: > 0 } segments || Total is not > 0 || bounds.Width <= 0)
        {
            return;
        }

        var fill = (double)GetValue(FillProperty);
        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, bounds.Width * fill, bounds.Height), Radius, Radius));
        var widths = Widths([.. segments.Select(s => s.Bytes)], Total.Value, bounds.Width);
        var x = 0d;
        for (var i = 0; i < segments.Count; i++)
        {
            if (widths[i] <= 0)
            {
                continue;
            }

            DrawSegment(drawingContext, segments[i].Tone, new Rect(x, 0, widths[i], bounds.Height));
            x += widths[i];
            drawingContext.DrawRectangle(Separator, null, new Rect(x, 0, Gap, bounds.Height));
            x += Gap;
        }

        drawingContext.Pop();

        // Par-dessus les parts, dont les teintes claires se confondraient avec le fond.
        drawingContext.DrawRoundedRectangle(null, outline, frame, Radius, Radius);
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) => DependencyProperty.Register(
        name, typeof(T), typeof(GaugeBar), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    private void DrawSegment(DrawingContext context, GaugeTone tone, Rect rect)
    {
        if (tone == GaugeTone.Marked)
        {
            DrawHatched(context, rect);
            return;
        }

        var brush = tone == GaugeTone.Used ? UsedBrush : TryFindResource("Brush." + tone) as Brush;
        context.DrawRectangle(brush, null, rect);
    }

    /// <summary>Hachures : la part concernée par l'action se distingue sans la couleur.</summary>
    private void DrawHatched(DrawingContext context, Rect rect)
    {
        const double step = 7;
        var pen = new Pen(UsedBrush, 2.4);
        context.PushClip(new RectangleGeometry(rect));
        for (var x = rect.Left - rect.Height; x < rect.Right + step; x += step)
        {
            context.DrawLine(pen, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
        }

        context.Pop();
    }

    private void Play()
    {
        if (_hasPlayed || !IsVisible || !IsLoaded)
        {
            return;
        }

        _hasPlayed = true;
        if (!Motion.IsReduced)
        {
            BeginAnimation(FillProperty, new DoubleAnimation(0, 1, Motion.GaugeFill)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
        }
    }
}
