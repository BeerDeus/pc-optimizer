using System.IO;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Settings;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class SettingsViewModelTests
{
    [Fact]
    public void Chaque_choix_est_enregistre_tout_de_suite()
    {
        var services = new FakeServices { Initial = new AppSettings() };
        var screen = Create(services);
        Assert.True(screen.IsSystemTheme);
        screen.IsDarkTheme = true;
        screen.ReduceMotion = true;
        screen.OldFile = screen.OldFileChoices.Single(c => c.Label == "2 ans");
        Assert.Equal(new AppSettings { Theme = AppTheme.Dark, ReduceMotion = true, OldFileMonths = 24 }, services.Saved[^1]);
        Assert.Equal(3, services.Saved.Count);
        Assert.False(screen.IsSystemTheme);
        Assert.Null(screen.PrimaryAction);
    }

    [Fact]
    public void Un_bouton_radio_decoche_ne_change_rien()
    {
        var services = new FakeServices { Initial = new AppSettings() };
        Create(services).IsSystemTheme = false;
        Assert.Empty(services.Saved);
    }

    [Fact]
    public void Un_enregistrement_impossible_est_signale_mais_le_choix_s_applique()
    {
        var services = new FakeServices { Initial = new AppSettings(), SaveError = new IOException("disque plein") };
        var screen = Create(services);
        screen.IsLightTheme = true;
        Assert.True(screen.IsLightTheme);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
        services.SaveError = null;
        screen.IsDarkTheme = true;
        Assert.Null(screen.Notice);
    }

    [Fact]
    public void Une_valeur_hors_liste_reste_proposee()
    {
        var screen = Create(new FakeServices { Initial = new AppSettings { OldFileMonths = 7, LargeFileMegabytes = 333 } });
        Assert.Equal("7 mois", screen.OldFile!.Label);
        Assert.Equal(333, screen.LargeFile!.Value);
    }

    [Fact]
    public void Masque_les_reglages_des_ecrans_non_livres()
    {
        Assert.False(Create(new FakeServices()).ShowsDiskSpaceSettings);
        Assert.True(Create(new FakeServices(), new FeatureSet(ScreenId.DiskSpace)).ShowsDiskSpaceSettings);
        Assert.True(Create(new FakeServices(), new FeatureSet(ScreenId.Cleanup)).ShowsRestorePointSetting);
    }

    private static SettingsViewModel Create(FakeServices services, FeatureSet? features = null) =>
        new(new AppSettingsService(services, services), features ?? new FeatureSet(ScreenId.Settings), services, services);
}
