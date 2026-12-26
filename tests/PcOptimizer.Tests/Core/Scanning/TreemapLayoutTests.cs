using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

public class TreemapLayoutTests
{
    private const double Tolerance = 1e-6;

    /// <summary>Sans marge ni regroupement : les propriétés géométriques sont exactes.</summary>
    private static readonly TreemapOptions Exact = new() { MaxDepth = 1, MinTileArea = 0, HeaderHeight = 0, Padding = 0 };

    [Fact]
    public void L_exemple_de_l_article_d_origine_est_reproduit()
    {
        // Bruls et al. : 6, 6, 4, 3, 2, 2, 1 dans un rectangle 6 × 4.
        var tiles = TreemapLayout.Compute(Tree(6, 6, 4, 3, 2, 2, 1), 6, 4, Exact);
        Assert.Equal(new(0, 0, 3, 2), tiles[0].Bounds);
        Assert.Equal(new(0, 2, 3, 2), tiles[1].Bounds);
        Near(new(3, 0, 12 / 7.0, 7 / 3.0), tiles[2].Bounds);
        Near(new(3 + (12 / 7.0), 0, 9 / 7.0, 7 / 3.0), tiles[3].Bounds);
    }

    [Fact]
    public void Aires_proportionnelles_sans_chevauchement_et_couverture_complete()
    {
        var random = new Random(12345);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var sizes = Enumerable.Range(0, random.Next(1, 40)).Select(_ => (long)Math.Pow(10, random.NextDouble() * 6) + 1).ToArray();
            var root = Tree(sizes);
            root.OwnFilesSize = random.Next(0, 3) * 1000;
            double width = random.Next(1, 2000), height = random.Next(1, 2000);

            var tiles = TreemapLayout.Compute(root, width, height, Exact);

            Assert.Equal(sizes.Length + (root.OwnFilesSize > 0 ? 1 : 0), tiles.Count);
            AssertPartition(tiles, new(0, 0, width, height));
            var total = (double)sizes.Sum() + root.OwnFilesSize;
            Assert.All(tiles, t => Assert.Equal(t.SizeOnDisk / total, Area(t.Bounds) / (width * height), Tolerance));
        }
    }

    [Fact]
    public void Les_niveaux_sont_emboites_dans_leur_parent()
    {
        var random = new Random(99);
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var root = RandomTree(random, 4);
            var options = new TreemapOptions { MaxDepth = 3, MinTileArea = 400 };
            var tiles = TreemapLayout.Compute(root, 1000, 600, options);

            AssertPartition([.. tiles.Where(t => t.Depth == 0)], new(0, 0, 1000, 600));
            Assert.All(tiles, t => Assert.InRange(t.Depth, 0, 2));
            foreach (var (tile, index) in tiles.Select((t, i) => (t, i)).Where(t => t.t.Depth > 0))
            {
                // Le conteneur est toujours dessiné avant, et contient entièrement la tuile.
                var container = tile.IsOwnFiles || tile.IsOthers ? tile.Folder : tile.Folder.Parent!;
                var parent = tiles.Take(index).Single(t => t.Folder == container && !t.IsOwnFiles && !t.IsOthers);
                Assert.Equal(parent.Depth + 1, tile.Depth);
                Assert.True(tile.Bounds.Y >= parent.Bounds.Y + options.HeaderHeight - Tolerance);
                AssertInside(tile.Bounds, parent.Bounds);
            }

            foreach (var level in tiles.Where(t => t.Depth > 0).GroupBy(t => t.IsOwnFiles || t.IsOthers ? t.Folder : t.Folder.Parent!))
            {
                var bounds = tiles.Single(t => t.Folder == level.Key && !t.IsOwnFiles && !t.IsOthers).Bounds;
                AssertPartition([.. level], new(bounds.X + 2, bounds.Y + 22, bounds.Width - 4, bounds.Height - 24));
            }
        }
    }

    [Fact]
    public void Les_petits_elements_sont_regroupes_dans_Autres_sans_perdre_de_taille()
    {
        var root = Tree([1_000_000, 500_000, .. Enumerable.Repeat(100L, 300)]);
        root.OwnFilesSize = 50;
        var tiles = TreemapLayout.Compute(root, 800, 500, new() { MaxDepth = 1 });

        Assert.Equal(3, tiles.Count);
        var others = tiles[^1];
        Assert.True(others.IsOthers);
        Assert.Same(root, others.Folder);
        Assert.Equal((300 * 100) + 50, others.SizeOnDisk);
        Assert.Equal(1_530_050, tiles.Sum(t => t.SizeOnDisk));
    }

    [Fact]
    public void Un_seul_petit_element_garde_son_nom()
    {
        var tiles = TreemapLayout.Compute(Tree(1_000_000, 1), 100, 100, new() { MaxDepth = 1 });
        Assert.Equal(2, tiles.Count);
        Assert.DoesNotContain(tiles, t => t.IsOthers);
    }

    [Fact]
    public void Une_foule_de_petits_dossiers_donne_une_seule_tuile()
    {
        var tile = Assert.Single(TreemapLayout.Compute(Tree([.. Enumerable.Repeat(1L, 50_000)]), 800, 500));
        Assert.True(tile.IsOthers);
        Assert.Equal(new(0, 0, 800, 500), tile.Bounds);
        Assert.Equal(50_000, tile.SizeOnDisk);
    }

    [Fact]
    public void Les_fichiers_directs_ont_leur_tuile()
    {
        var root = Tree(100);
        root.OwnFilesSize = 300;
        var tiles = TreemapLayout.Compute(root, 100, 100, Exact);
        Assert.True(tiles[0] is { IsOwnFiles: true, SizeOnDisk: 300 });
        Assert.Same(root, tiles[0].Folder);
        Assert.Equal(7500, Area(tiles[0].Bounds), Tolerance);
    }

    [Fact]
    public void Les_tailles_nulles_sont_ignorees()
    {
        Assert.Empty(TreemapLayout.Compute(Tree(0, 0), 100, 100));
        Assert.Empty(TreemapLayout.Compute(new FolderNode { Name = "vide" }, 100, 100));
        Assert.Equal(new(0, 0, 100, 100), Assert.Single(TreemapLayout.Compute(Tree(0, 5, 0), 100, 100, Exact)).Bounds);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, -5)]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.PositiveInfinity)]
    public void Une_zone_inutilisable_ne_donne_rien(double width, double height) =>
        Assert.Empty(TreemapLayout.Compute(Tree(1, 2), width, height));

    [Fact]
    public void Des_rapports_extremes_ne_donnent_ni_NaN_ni_debordement()
    {
        var root = Tree([long.MaxValue / 4, 1L << 40, 1, 1, .. Enumerable.Repeat(3L, 20)]);
        foreach (var (width, height) in new[] { (1000.0, 700.0), (3000.0, 0.01), (1e-9, 1e9) })
        {
            Assert.All(TreemapLayout.Compute(root, width, height, Exact), t =>
            {
                Assert.True(double.IsFinite(t.Bounds.X + t.Bounds.Y + t.Bounds.Width + t.Bounds.Height));
                AssertInside(t.Bounds, new(0, 0, width, height));
            });
        }
    }

    [Fact]
    public void Le_resultat_est_stable()
    {
        var first = TreemapLayout.Compute(RandomTree(new Random(5), 3), 900, 500);
        var second = TreemapLayout.Compute(RandomTree(new Random(5), 3), 900, 500);
        Assert.Equal(first.Select(t => (t.Folder.Name, t.Bounds)), second.Select(t => (t.Folder.Name, t.Bounds)));

        // L'ordre des enfants fourni ne change rien.
        var shuffled = Tree(5, 5, 9);
        shuffled.Children.Reverse();
        Assert.Equal(
            TreemapLayout.Compute(Tree(5, 5, 9), 90, 50, Exact).Select(t => (t.Folder.Name, t.Bounds)),
            TreemapLayout.Compute(shuffled, 90, 50, Exact).Select(t => (t.Folder.Name, t.Bounds)));
    }

    private static FolderNode Tree(params long[] sizes)
    {
        var root = new FolderNode { Name = @"C:\", SizeOnDisk = sizes.Sum() };
        root.Children.AddRange(sizes.Select((s, i) => new FolderNode { Name = $"d{i:0000}", Parent = root, SizeOnDisk = s }));
        return root;
    }

    private static FolderNode RandomTree(Random random, int depth, FolderNode? parent = null, string name = @"C:\")
    {
        var node = new FolderNode { Name = name, Parent = parent, OwnFilesSize = random.Next(0, 3) * random.Next(1, 5000) };
        if (depth > 0)
        {
            node.Children.AddRange(
                Enumerable.Range(0, random.Next(0, 9)).Select(i => RandomTree(random, depth - 1, node, $"{depth}-{i}")));
        }

        node.SizeOnDisk = node.OwnFilesSize + node.Children.Sum(c => c.SizeOnDisk);
        return node;
    }

    private static void AssertPartition(IReadOnlyList<TreemapTile> tiles, TreemapRect area)
    {
        if (tiles.Count == 0)
        {
            return;
        }

        Assert.Equal(Area(area), tiles.Sum(t => Area(t.Bounds)), Area(area) * Tolerance);
        for (var i = 0; i < tiles.Count; i++)
        {
            AssertInside(tiles[i].Bounds, area);
            for (var j = i + 1; j < tiles.Count; j++)
            {
                var (a, b) = (tiles[i].Bounds, tiles[j].Bounds);
                var overlapX = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                var overlapY = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                Assert.True(overlapX <= Tolerance || overlapY <= Tolerance, $"{a} chevauche {b}");
            }
        }
    }

    private static void AssertInside(TreemapRect inner, TreemapRect outer)
    {
        Assert.True(inner is { Width: >= 0, Height: >= 0 }, inner.ToString());
        Assert.True(inner.X >= outer.X - Tolerance && inner.Y >= outer.Y - Tolerance, $"{inner} hors de {outer}");
        Assert.True(inner.X + inner.Width <= outer.X + outer.Width + Tolerance, $"{inner} hors de {outer}");
        Assert.True(inner.Y + inner.Height <= outer.Y + outer.Height + Tolerance, $"{inner} hors de {outer}");
    }

    private static void Near(TreemapRect expected, TreemapRect actual)
    {
        Assert.Equal(expected.X, actual.X, Tolerance);
        Assert.Equal(expected.Y, actual.Y, Tolerance);
        Assert.Equal(expected.Width, actual.Width, Tolerance);
        Assert.Equal(expected.Height, actual.Height, Tolerance);
    }

    private static double Area(TreemapRect rect) => rect.Width * rect.Height;
}
