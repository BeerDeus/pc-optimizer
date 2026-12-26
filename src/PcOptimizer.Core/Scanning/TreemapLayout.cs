namespace PcOptimizer.Core.Scanning;

public sealed record TreemapOptions
{
    /// <summary>Nombre de niveaux dessinés sous le dossier affiché.</summary>
    public int MaxDepth { get; init; } = 2;

    /// <summary>Surface en dessous de laquelle un élément rejoint « Autres ».</summary>
    public double MinTileArea { get; init; } = 600;

    /// <summary>Bande gardée en haut d'un dossier détaillé, pour son nom.</summary>
    public double HeaderHeight { get; init; } = 22;

    /// <summary>Marge entre un dossier détaillé et son contenu.</summary>
    public double Padding { get; init; } = 2;
}

/// <summary>
/// Treemap « squarified » (Bruls, Huizing, van Wijk) : des tuiles proches du carré, d'aire proportionnelle à la place
/// occupée. Résultat identique pour les mêmes données ; un parent précède toujours ses enfants.
/// </summary>
public static class TreemapLayout
{
    private const int MaxSupportedDepth = 8;

    public static IReadOnlyList<TreemapTile> Compute(FolderNode root, double width, double height, TreemapOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        options ??= new TreemapOptions();
        var tiles = new List<TreemapTile>();
        if (!IsUsable(width) || !IsUsable(height) || options.MaxDepth < 1)
        {
            return tiles;
        }

        AddLevel(root, new(0, 0, width, height), 0, options, tiles);
        var maxDepth = Math.Min(options.MaxDepth, MaxSupportedDepth);
        for (var i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            if (!tile.IsOwnFiles && !tile.IsOthers && tile.Depth + 1 < maxDepth && Inner(tile.Bounds, options) is { } inner)
            {
                AddLevel(tile.Folder, inner, tile.Depth + 1, options, tiles);
            }
        }

        return tiles;
    }

    private static void AddLevel(FolderNode folder, TreemapRect area, int depth, TreemapOptions options, List<TreemapTile> tiles)
    {
        var items = folder.Children.Where(c => c.SizeOnDisk > 0).Select(c => new Item(c, c.SizeOnDisk, Kind.Folder)).ToList();
        if (folder.OwnFilesSize > 0)
        {
            items.Add(new(folder, folder.OwnFilesSize, Kind.OwnFiles));
        }

        if (items.Count == 0)
        {
            return;
        }

        items.Sort(Compare);
        var total = items.Sum(i => (double)i.Size);
        var minSize = Math.Max(0, options.MinTileArea) / (area.Width * area.Height) * total;
        var visible = items.FindIndex(i => i.Size < minSize);
        if (visible == 0)
        {
            // Rien n'est assez grand pour être dessiné : le dossier reste une tuile pleine.
            if (depth == 0)
            {
                tiles.Add(new(folder, area, depth, IsOwnFiles: false) { IsOthers = true, SizeOnDisk = Sum(items) });
            }

            return;
        }

        if (visible > 0 && visible < items.Count - 1)
        {
            var others = Sum(items.GetRange(visible, items.Count - visible));
            items.RemoveRange(visible, items.Count - visible);
            items.Add(new(folder, others, Kind.Others));
        }

        Squarify(items, area, depth, tiles);
    }

    private static void Squarify(List<Item> items, TreemapRect area, int depth, List<TreemapTile> tiles)
    {
        var remaining = items.Sum(i => (double)i.Size);
        var start = 0;
        while (start < items.Count)
        {
            var scale = area.Width * area.Height / remaining;
            var side = Math.Min(area.Width, area.Height);
            var row = (double)items[start].Size;
            var end = start + 1;
            while (end < items.Count
                && Worst(items, start, end + 1, row + items[end].Size, scale, side) <= Worst(items, start, end, row, scale, side))
            {
                row += items[end].Size;
                end++;
            }

            // Chaque part est prise sur ce qui RESTE : la dernière rangée comble exactement la zone.
            var isLast = end == items.Count;
            var alongHeight = area.Width >= area.Height;
            var thickness = (alongHeight ? area.Width : area.Height) * (isLast ? 1 : Math.Min(1, row / remaining));
            PlaceRow(items, start, end, row, alongHeight, thickness, area, depth, tiles);
            area = alongHeight
                ? area with { X = area.X + thickness, Width = Math.Max(0, area.Width - thickness) }
                : area with { Y = area.Y + thickness, Height = Math.Max(0, area.Height - thickness) };
            remaining -= row;
            start = end;
            if (!isLast && (remaining <= 0 || area.Width <= 0 || area.Height <= 0))
            {
                // Précision épuisée (rapports de taille extrêmes) : le reste ferait moins d'un point.
                return;
            }
        }
    }

    private static void PlaceRow(
        List<Item> items, int start, int end, double rowSize, bool alongHeight, double thickness,
        TreemapRect area, int depth, List<TreemapTile> tiles)
    {
        var length = alongHeight ? area.Height : area.Width;
        var offset = 0.0;
        for (var i = start; i < end; i++)
        {
            var extent = i == end - 1 ? length - offset : Math.Min(length - offset, length * (items[i].Size / rowSize));
            var bounds = alongHeight
                ? new TreemapRect(area.X, area.Y + offset, thickness, extent)
                : new TreemapRect(area.X + offset, area.Y, extent, thickness);
            tiles.Add(new(items[i].Folder, bounds, depth, items[i].Kind == Kind.OwnFiles)
            {
                IsOthers = items[i].Kind == Kind.Others,
                SizeOnDisk = items[i].Size,
            });
            offset += extent;
        }
    }

    /// <summary>Pire rapport longueur/largeur de la rangée. « Autres », placé en dernier, peut être le plus grand.</summary>
    private static double Worst(List<Item> items, int start, int end, double rowSize, double scale, double side)
    {
        var smallest = (double)Math.Min(items[start].Size, items[end - 1].Size) * scale;
        var largest = (double)Math.Max(items[start].Size, items[end - 1].Size) * scale;
        var row = rowSize * scale;
        return Math.Max(side * side * largest / (row * row), row * row / (side * side * smallest));
    }

    private static TreemapRect? Inner(TreemapRect bounds, TreemapOptions options)
    {
        var padding = Math.Max(0, options.Padding);
        var top = Math.Max(padding, options.HeaderHeight);
        var inner = new TreemapRect(
            bounds.X + padding, bounds.Y + top, bounds.Width - (2 * padding), bounds.Height - top - padding);
        return inner.Width > 0 && inner.Height > 0 && inner.Width * inner.Height >= 2 * options.MinTileArea ? inner : null;
    }

    private static int Compare(Item a, Item b)
    {
        var result = b.Size.CompareTo(a.Size);
        result = result != 0 ? result : a.Kind.CompareTo(b.Kind);
        return result != 0 ? result : PathOrder.Compare(a.Folder.Name, b.Folder.Name);
    }

    private static long Sum(List<Item> items) => items.Sum(i => i.Size);

    private static bool IsUsable(double length) => double.IsFinite(length) && length > 0;

    private enum Kind
    {
        Folder,
        OwnFiles,
        Others,
    }

    private readonly record struct Item(FolderNode Folder, long Size, Kind Kind);
}
