using PcOptimizer.Core.Common;

namespace PcOptimizer.Tests.Core.Common;

public class FormatTests
{
    [Theory]
    [InlineData(null, "inconnu")]
    [InlineData(0L, "0 o")]
    [InlineData(1023L, "1023 o")]
    [InlineData(1536L, "1,5 Ko")]
    [InlineData(13_314_398_618L, "12,4 Go")]
    [InlineData(-1048576L, "-1 Mo")]
    public void Tailles(long? bytes, string expected) =>
        Assert.Equal(expected, Format.Size(bytes).Replace('\u00A0', ' '));

    [Fact]
    public void Une_donnee_absente_est_inconnue()
    {
        Assert.Equal("inconnu", Format.Percent(null));
        Assert.Equal("inconnu", Format.Percent(double.NaN));
        Assert.Equal("inconnu", Format.Temperature(null));
        Assert.Equal("inconnu", Format.Date(null));
        Assert.Equal("inconnu", Format.Duration(null));
        Assert.Equal("inconnu", Format.Text("  "));
    }

    [Fact]
    public void Durees()
    {
        Assert.Equal("3 jours 4 h", Format.Duration(new TimeSpan(3, 4, 5, 0)).Replace('\u00A0', ' '));
        Assert.Equal("1 h 05 min", Format.Duration(new TimeSpan(1, 5, 0)).Replace('\u00A0', ' '));
        Assert.Equal("42 s", Format.Duration(TimeSpan.FromSeconds(42)).Replace('\u00A0', ' '));
    }
}
