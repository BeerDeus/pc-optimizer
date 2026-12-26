using PcOptimizer.App.Controls;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Tests.App;

public class GaugeTests
{
    private const long Go = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(100, 50, GaugeLevel.Comfortable, null)]
    [InlineData(100, 15, GaugeLevel.Comfortable, null)]
    [InlineData(100, 14, GaugeLevel.Low, "Peu de place")]
    [InlineData(100, 5, GaugeLevel.Low, "Peu de place")]
    [InlineData(100, 4, GaugeLevel.Critical, "Presque plein")]
    [InlineData(100, 0, GaugeLevel.Critical, "Presque plein")]
    public void Le_niveau_suit_la_place_libre(long total, long free, GaugeLevel level, string? text)
    {
        var gauge = Volume(total * Go, free * Go);
        Assert.Equal(level, gauge.Level);
        Assert.Equal(text, gauge.LevelText);
    }

    [Fact]
    public void Une_taille_inconnue_n_est_pas_un_disque_plein()
    {
        var gauge = Volume(null, null);
        Assert.False(gauge.IsKnown);
        Assert.Equal("Taille inconnue", gauge.FreeText);
        Assert.Null(gauge.LevelText);
        Assert.Empty(gauge.Segments);
        Assert.DoesNotContain("0", gauge.AccessibleText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "1\u00A0Go libre")]
    [InlineData(2, "2\u00A0Go libres")]
    [InlineData(12, "12\u00A0Go libres")]
    public void Accorde_libre(long free, string expected) => Assert.Equal(expected, Volume(100 * Go, free * Go).FreeText);

    [Fact]
    public void Le_texte_accessible_dit_tout_ce_que_montre_la_jauge()
    {
        var gauge = new GaugeModel
        {
            Title = "Disque D:",
            TotalBytes = 100 * Go,
            FreeBytes = 60 * Go,
            Segments = [new("Occupé", 40 * Go)],
            FreeAfterBytes = 50 * Go,
            SegmentsAfter = [new("Occupé", 40 * Go), new("Fichiers déplacés", 10 * Go, GaugeTone.Marked)],
        };
        Assert.Equal(
            "Disque D:, 60\u00A0Go libres sur 100\u00A0Go, Occupé : 40\u00A0Go, Fichiers déplacés : 10\u00A0Go, après l'action : 50\u00A0Go libres",
            gauge.AccessibleText);
    }

    [Fact]
    public void Les_segments_restent_dans_la_barre_et_visibles()
    {
        var widths = GaugeBar.Widths([970, 1, 0, 1, 28], 1000, 200);
        Assert.All(new[] { 1, 3 }, i => Assert.True(widths[i] >= 2.5));
        Assert.Equal(0, widths[2]);
        Assert.True(widths.Sum() + (3 * 2) <= 200.001);

        // Plein à 100 % : un seul segment occupe toute la barre.
        Assert.Equal([200d], GaugeBar.Widths([1000], 1000, 200));
        Assert.Equal([0d], GaugeBar.Widths([1000], 0, 200));
    }

    private static GaugeModel Volume(long? total, long? free) => GaugeModel.FromVolume(
        new VolumeInfo { Root = @"C:\", TotalBytes = total, FreeBytes = free, IsSystem = true });
}
