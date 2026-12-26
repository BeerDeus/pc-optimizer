using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.Core.Startup;

public class StartupApprovedValueTests
{
    private static readonly DateTimeOffset Date = new(2026, 3, 1, 10, 20, 30, TimeSpan.FromHours(1));

    [Theory]
    [InlineData("", true)] // valeur absente : activé
    [InlineData("02", true)]
    [InlineData("00", true)]
    [InlineData("020000000000000000000000", true)]
    [InlineData("060000000000000000000000", true)]
    [InlineData("03", false)]
    [InlineData("01", false)]
    [InlineData("030000000000000000000000", false)]
    [InlineData("0700000000000000", false)]
    [InlineData("03000000FFFFFFFFFFFFFFFF", false)] // date négative
    [InlineData("03000000FFFFFFFFFFFFFF7F", false)] // date hors limites
    public void Lecture_de_l_etat_sans_date_valable(string hex, bool enabled) =>
        Assert.Equal(new StartupApprovedState(enabled, null), StartupApprovedValue.Decode(Convert.FromHexString(hex)));

    [Fact]
    public void Valeur_reelle_du_gestionnaire_des_taches()
    {
        // 0x01D9A5F3C0000000 en petit-boutiste.
        var state = StartupApprovedValue.Decode(Convert.FromHexString("03000000000000C0F3A5D901"));
        Assert.False(state.IsEnabled);
        Assert.Equal(DateTimeOffset.FromFileTime(0x01D9A5F3C0000000), state.DisabledAt);
    }

    [Fact]
    public void Desactiver_enregistre_la_date_et_se_relit()
    {
        var value = StartupApprovedValue.Encode(false, Date);
        Assert.Equal(StartupApprovedValue.Length, value.Length);
        Assert.Equal([3, 0, 0, 0], value[..4]);
        Assert.Equal(new StartupApprovedState(false, Date.ToUniversalTime()), StartupApprovedValue.Decode(value));
    }

    [Fact]
    public void Activer_remet_la_date_a_zero() =>
        Assert.Equal(Convert.FromHexString("020000000000000000000000"), StartupApprovedValue.Encode(true, Date, StartupApprovedValue.Encode(false, Date)));

    [Theory]
    [InlineData("06", false, 0x07)]
    [InlineData("07", true, 0x06)]
    [InlineData("06", true, 0x06)]
    [InlineData("02", false, 0x03)]
    [InlineData("00", false, 0x03)]
    [InlineData("01", true, 0x02)]
    public void La_variante_utilisee_par_windows_est_conservee(string previous, bool enabled, byte expected) =>
        Assert.Equal(expected, StartupApprovedValue.Encode(enabled, Date, Convert.FromHexString(previous))[0]);
}
