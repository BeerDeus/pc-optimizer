using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Carte d'un dossier : une tuile par sous-dossier, d'aire proportionnelle à la place occupée. Tout est dessiné par un seul
/// élément. Un clic ou les flèches choisissent une tuile, double-clic ou Entrée l'ouvrent, Retour arrière remonte.
/// </summary>
public sealed class Treemap : FrameworkElement
{
    private const int ToneCount = 6;
    private const double TextMargin = 8;
    private const double MinTextWidth = 44;
    private const double MinTextHeight = 24;
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static readonly DependencyProperty FolderProperty = DependencyProperty.Register(
        nameof(Folder), typeof(FolderNode), typeof(Treemap), new PropertyMetadata(null, OnFolderChanged));

    public static readonly DependencyProperty SelectedTileProperty = DependencyProperty.Register(
        nameof(SelectedTile),
        typeof(TreemapTile),
        typeof(Treemap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(
        nameof(OpenCommand), typeof(ICommand), typeof(Treemap), new PropertyMetadata(null));

    public static readonly DependencyProperty UpCommandProperty = DependencyProperty.Register(
        nameof(UpCommand), typeof(ICommand), typeof(Treemap), new PropertyMetadata(null));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(Treemap),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryForegroundProperty = RegisterBrush(nameof(SecondaryForeground));
    public static readonly DependencyProperty NeutralBrushProperty = RegisterBrush(nameof(NeutralBrush));
    public static readonly DependencyProperty GapBrushProperty = RegisterBrush(nameof(GapBrush));
    public static readonly DependencyProperty SelectionBrushProperty = RegisterBrush(nameof(SelectionBrush));

    private static readonly TreemapOptions Options = new() { MaxDepth = 3 };

    private readonly ToolTip _toolTip = new();
    private IReadOnlyList<TreemapTile> _tiles = [];
    private Dictionary<FolderNode, int> _tones = [];
    private TreemapTile? _hovered;

    public Treemap()
    {
        Focusable = true;
        ClipToBounds = true;
        ToolTip = _toolTip;
        ToolTipService.SetInitialShowDelay(this, 400);
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    public FolderNode? Folder
    {
        get => (FolderNode?)GetValue(FolderProperty);
        set => SetValue(FolderProperty, value);
    }

    public TreemapTile? SelectedTile
    {
        get => (TreemapTile?)GetValue(SelectedTileProperty);
        set => SetValue(SelectedTileProperty, value);
    }

    /// <summary>Reçoit le <see cref="FolderNode"/> à ouvrir.</summary>
    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public ICommand? UpCommand
    {
        get => (ICommand?)GetValue(UpCommandProperty);
        set => SetValue(UpCommandProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public Brush? SecondaryForeground
    {
        get => (Brush?)GetValue(SecondaryForegroundProperty);
        set => SetValue(SecondaryForegroundProperty, value);
    }

    /// <summary>Fichiers directs et regroupement « Autres ».</summary>
    public Brush? NeutralBrush
    {
        get => (Brush?)GetValue(NeutralBrushProperty);
        set => SetValue(NeutralBrushProperty, value);
    }

    public Brush? GapBrush
    {
        get => (Brush?)GetValue(GapBrushProperty);
        set => SetValue(GapBrushProperty, value);
    }

    public Brush? SelectionBrush
    {
        get => (Brush?)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    internal IReadOnlyList<TreemapTile> Tiles => _tiles;

    public static string NameOf(TreemapTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        return tile.IsOthers ? ScanTexts.OthersTile : tile.IsOwnFiles ? ScanTexts.OwnFilesTile : FolderNames.Display(tile.Folder);
    }

    /// <summary>
    /// Tuile voisine dans la direction demandée : la plus proche, en préférant celles qui sont en face.
    /// Seul le premier niveau est parcouru ; on entre dans un dossier en l'ouvrant.
    /// </summary>
    internal static TreemapTile? Neighbor(IReadOnlyList<TreemapTile> tiles, TreemapTile? from, Key direction)
    {
        var level = tiles.Where(t => t.Depth == 0).ToList();
        if (from is null)
        {
            return level.FirstOrDefault();
        }

        var origin = Center(from.Depth == 0 ? from : level.FirstOrDefault(t => Contains(t.Bounds, Center(from))) ?? from);
        return level
            .Where(t => t != from)
            .Select(t => (Tile: t, Offset: Center(t) - origin))
            .Where(c => direction switch
            {
                Key.Left => c.Offset.X < -1,
                Key.Right => c.Offset.X > 1,
                Key.Up => c.Offset.Y < -1,
                _ => c.Offset.Y > 1,
            })
            .OrderBy(c => direction is Key.Left or Key.Right
                ? Math.Abs(c.Offset.X) + (2 * Math.Abs(c.Offset.Y))
                : Math.Abs(c.Offset.Y) + (2 * Math.Abs(c.Offset.X)))
            .Select(c => c.Tile)
            .FirstOrDefault();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var selected = SelectedTile;
        ComputeTiles();

        // Même élément, nouvelle position.
        if (selected is not null)
        {
            SelectedTile = _tiles.FirstOrDefault(t => t.Folder == selected.Folder && t.IsOthers == selected.IsOthers && t.IsOwnFiles == selected.IsOwnFiles);
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        // Fond entier : sans lui, les interstices ne recevraient pas la souris.
        drawingContext.DrawRectangle(GapBrush ?? Brushes.Transparent, null, new Rect(RenderSize));
        var scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var tile in _tiles)
        {
            DrawTile(drawingContext, tile, scale);
        }

        if (_hovered is { } hovered && hovered != SelectedTile)
        {
            Outline(drawingContext, hovered, 1);
        }

        if (SelectedTile is { } selected)
        {
            Outline(drawingContext, selected, 2.5);
        }

        if (IsKeyboardFocused)
        {
            var ring = new Rect(RenderSize);
            ring.Inflate(-1, -1);
            drawingContext.DrawRoundedRectangle(null, new Pen(SelectionBrush, 2), ring, 4, 4);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var tile = HitTile(e.GetPosition(this));
        if (tile == _hovered)
        {
            return;
        }

        _hovered = tile;
        _toolTip.Content = tile is null ? null : $"{NameOf(tile)} : {Format.Size(tile.SizeOnDisk)}";
        _toolTip.Visibility = tile is null ? Visibility.Collapsed : Visibility.Visible;
        Cursor = tile is null ? null : Cursors.Hand;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (HitTile(e.GetPosition(this)) is { } tile)
        {
            SelectedTile = tile;
            if (e.ClickCount == 2)
            {
                Open(tile);
            }
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down:
                SelectedTile = Neighbor(_tiles, SelectedTile, e.Key) ?? SelectedTile;
                e.Handled = true;
                break;
            case Key.Enter when SelectedTile is { } tile:
                Open(tile);
                e.Handled = true;
                break;
            case Key.Back when UpCommand?.CanExecute(null) == true:
                UpCommand.Execute(null);
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TreemapAutomationPeer(this);

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(Treemap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static void OnFolderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var map = (Treemap)d;
        map._hovered = null;
        map.SelectedTile = null;
        map.ComputeTiles();
    }

    private static bool Contains(TreemapRect rect, Point point) =>
        point.X >= rect.X && point.X < rect.X + rect.Width && point.Y >= rect.Y && point.Y < rect.Y + rect.Height;

    private static Point Center(TreemapTile tile) =>
        new(tile.Bounds.X + (tile.Bounds.Width / 2), tile.Bounds.Y + (tile.Bounds.Height / 2));

    private void ComputeTiles()
    {
        // Un dossier sans sous-dossier reste une tuile pleine : y encadrer « Fichiers de ce dossier » n'apprendrait rien.
        _tiles = Folder is { } folder
            ? [.. TreemapLayout.Compute(folder, ActualWidth, ActualHeight, Options)
                .Where(t => t.Depth == 0 || !t.IsOwnFiles || t.Folder.Children.Exists(c => c.SizeOnDisk > 0))]
            : [];

        // Une teinte par élément du premier niveau, reprise par son contenu.
        _tones = [];
        foreach (var tile in _tiles.Where(t => t.Depth == 0 && !t.IsOthers && !t.IsOwnFiles))
        {
            _tones[tile.Folder] = (_tones.Count % ToneCount) + 1;
        }

        InvalidateVisual();
    }

    private void Open(TreemapTile tile)
    {
        // Une tuile du second niveau, ou « Autres » d'un dossier, ouvre le dossier où elle se trouve.
        if (tile.Folder != Folder && OpenCommand?.CanExecute(tile.Folder) == true)
        {
            OpenCommand.Execute(tile.Folder);
        }
    }

    private TreemapTile? HitTile(Point point) => _tiles.LastOrDefault(t => Contains(t.Bounds, point));

    private int ToneOf(FolderNode folder)
    {
        for (var node = folder; node is not null && node != Folder; node = node.Parent)
        {
            if (_tones.TryGetValue(node, out var tone))
            {
                return tone;
            }
        }

        return 0;
    }

    private void DrawTile(DrawingContext context, TreemapTile tile, double scale)
    {
        var rect = new Rect(tile.Bounds.X, tile.Bounds.Y, tile.Bounds.Width, tile.Bounds.Height);
        if (rect.Width < 2 || rect.Height < 2)
        {
            return;
        }

        var inner = new Rect(rect.X + 0.5, rect.Y + 0.5, rect.Width - 1, rect.Height - 1);
        var tone = tile is { IsOthers: true, Depth: 0 } or { IsOwnFiles: true, Depth: 0 } ? 0 : ToneOf(tile.Folder);
        var brush = tone == 0 ? NeutralBrush : TryFindResource("Brush.Tree" + tone.ToString(CultureInfo.InvariantCulture)) as Brush;
        context.DrawRoundedRectangle(brush, new Pen(GapBrush, 1), inner, 3, 3);
        if (rect.Width < MinTextWidth || rect.Height < MinTextHeight)
        {
            return;
        }

        var width = rect.Width - (2 * TextMargin);
        var name = Text(NameOf(tile), tile.Depth == 0 ? 13 : 12, FontWeights.SemiBold, Foreground, width, scale);
        var isDetailed = HasContent(tile);
        var size = Text(Format.Size(tile.SizeOnDisk), 12, FontWeights.Normal, SecondaryForeground ?? Foreground, width, scale);
        context.PushClip(new RectangleGeometry(inner));
        if (isDetailed)
        {
            // Bande de titre : nom à gauche, taille à droite si elle tient.
            context.DrawText(name, new Point(rect.X + TextMargin, rect.Y + 3));
            if (name.Width + size.Width + 12 < width)
            {
                context.DrawText(size, new Point(rect.Right - TextMargin - size.Width, rect.Y + 4));
            }
        }
        else
        {
            context.DrawText(name, new Point(rect.X + TextMargin, rect.Y + 5));
            if (rect.Height >= name.Height + size.Height + 8)
            {
                context.DrawText(size, new Point(rect.X + TextMargin, rect.Y + 5 + name.Height));
            }
        }

        context.Pop();
    }

    private bool HasContent(TreemapTile tile) =>
        !tile.IsOthers && !tile.IsOwnFiles && _tiles.Any(t => t.Depth == tile.Depth + 1 && Contains(tile.Bounds, Center(t)));

    private FormattedText Text(string text, double size, FontWeight weight, Brush brush, double maxWidth, double scale) =>
        new(
            text,
            French,
            FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            scale)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    private void Outline(DrawingContext context, TreemapTile tile, double thickness)
    {
        var rect = new Rect(tile.Bounds.X, tile.Bounds.Y, tile.Bounds.Width, tile.Bounds.Height);
        if (rect.Width > thickness && rect.Height > thickness)
        {
            rect.Inflate(-thickness / 2, -thickness / 2);
            context.DrawRoundedRectangle(null, new Pen(SelectionBrush, thickness), rect, 3, 3);
        }
    }

    /// <summary>La tuile choisie est annoncée par le texte placé sous la carte ; la liste équivalente est à un bouton.</summary>
    private sealed class TreemapAutomationPeer(Treemap owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetLocalizedControlTypeCore() => "carte";

        protected override string GetClassNameCore() => nameof(Treemap);

        protected override string GetNameCore() =>
            $"Carte de {((Treemap)Owner).Folder?.FullPath}. Flèches pour choisir un dossier, Entrée pour l'ouvrir, Retour arrière pour remonter.";

        protected override bool IsKeyboardFocusableCore() => true;
    }
}
