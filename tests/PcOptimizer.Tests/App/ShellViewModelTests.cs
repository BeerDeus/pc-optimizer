using PcOptimizer.App.Composition;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class ShellViewModelTests
{
    private readonly FakeServices _services = new();

    [Fact]
    public void Demarre_sur_l_accueil_et_lit_les_disques()
    {
        var shell = Create();
        Assert.IsType<HomeViewModel>(shell.CurrentScreen);
        Assert.Equal(1, _services.StorageReads);
        Assert.Equal(0, _services.CollectCount);
    }

    [Fact]
    public void Tous_les_ecrans_livres_s_ouvrent()
    {
        var shell = Create();
        foreach (var screen in FeatureSet.Delivered.Screens)
        {
            Assert.True(shell.CanNavigate(screen.Id), $"{screen.Title} est livré mais n'est pas construit dans ShellFactory.");
            shell.Navigate(screen.Id);
            Assert.Equal(screen.Title, shell.CurrentScreen!.Title);
        }
    }

    [Fact]
    public void Un_ecran_non_livre_est_masque_et_inaccessible()
    {
        var shell = Create(new FeatureSet(ScreenId.Home, ScreenId.Settings));
        Assert.Equal([ScreenId.Home, ScreenId.Settings], shell.Screens.Select(s => s.Id));
        shell.NavigateByNumberCommand.Execute("2");
        shell.Navigate(ScreenId.Cleanup);
        Assert.False(shell.CanNavigate(ScreenId.Cleanup));
        Assert.IsType<HomeViewModel>(shell.CurrentScreen);
    }

    [Fact]
    public void Les_raccourcis_gardent_leur_numero_meme_si_des_ecrans_sont_masques()
    {
        var shell = Create(new FeatureSet(ScreenId.Home, ScreenId.Settings));
        shell.NavigateByNumberCommand.Execute("8");
        Assert.IsType<SettingsViewModel>(shell.CurrentScreen);
        Assert.Equal("Ctrl+8", ScreenCatalog.Get(ScreenId.Settings).Shortcut);
        shell.NavigateByNumberCommand.Execute("9");
        shell.NavigateByNumberCommand.Execute("abc");
        Assert.IsType<SettingsViewModel>(shell.CurrentScreen);
    }

    [Fact]
    public void Un_ecran_garde_son_etat_quand_on_y_revient()
    {
        var shell = Create();
        var home = shell.CurrentScreen;
        shell.Navigate(ScreenId.Diagnostic);
        shell.Navigate(ScreenId.Home);
        Assert.Same(home, shell.CurrentScreen);
    }

    [Fact]
    public async Task Un_recapitulatif_ouvert_bloque_la_navigation()
    {
        var shell = Create();
        var result = shell.ShowRecapAsync(Recaps.Reversible);
        shell.Navigate(ScreenId.Settings);
        Assert.IsType<HomeViewModel>(shell.CurrentScreen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => shell.ShowRecapAsync(Recaps.Blocked));

        shell.Dialog!.CloseCommand.Execute(null);
        Assert.Null(await result);
        Assert.False(shell.HasDialog);
        shell.Navigate(ScreenId.Settings);
        Assert.IsType<SettingsViewModel>(shell.CurrentScreen);
    }

    [Fact]
    public async Task L_analyse_continue_quand_on_change_d_ecran()
    {
        _services.CollectGate = new TaskCompletionSource();
        var shell = Create();
        shell.CurrentScreen!.PrimaryAction!.Command.Execute(null);
        shell.Navigate(ScreenId.Settings);
        Assert.True(shell.Operation.IsRunning);
        _services.CollectGate.SetResult();
        await Wait.UntilAsync(() => !shell.Operation.IsRunning);
        shell.Navigate(ScreenId.Diagnostic);
        Assert.True(Assert.IsType<DiagnosticViewModel>(shell.CurrentScreen).HasResult);
    }

    [Fact]
    public void Une_erreur_imprevue_s_affiche_et_se_ferme()
    {
        var shell = Create();
        shell.ReportUnexpectedError();
        var notice = shell.ErrorNotice!;
        notice.ActionCommand!.Execute(null);
        Assert.Equal([_services.DirectoryPath], _services.Opened);
        notice.DismissCommand!.Execute(null);
        Assert.Null(shell.ErrorNotice);
    }

    private ShellViewModel Create(FeatureSet? features = null) =>
        ShellFactory.Create(_services.ToAppServices(), new AppSettingsService(_services, _services), features);
}
