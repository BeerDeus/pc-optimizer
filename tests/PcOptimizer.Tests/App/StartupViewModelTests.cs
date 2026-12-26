using System.IO;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class StartupViewModelTests
{
    private readonly FakeServices _services = new();
    private readonly FakeDialogs _dialogs;

    public StartupViewModelTests() => _dialogs = new FakeDialogs(_services);

    private FakeStartup Startup => _services.Startup;

    [Fact]
    public async Task Liste_les_programmes_actives_d_abord()
    {
        var screen = await ActivatedAsync();
        Assert.StartsWith("6\u00A0programmes activés sur 7", screen.Summary, StringComparison.Ordinal);
        Assert.Equal("Microsoft Teams", screen.Items[^1].Name);
        Assert.Null(screen.Message);
        Assert.Single(screen.Issues);
        Assert.Null(screen.PrimaryAction);
    }

    [Fact]
    public async Task L_interrupteur_demande_puis_suit_l_etat_reel()
    {
        var screen = await ActivatedAsync();
        Item(screen, "Spotify").IsOn = false;
        await Wait.UntilAsync(() => !Item(screen, "Spotify").IsOn);
        Assert.Equal("Désactivé", Item(screen, "Spotify").StateText);
        Assert.Single(_dialogs.Shown);
    }

    [Fact]
    public async Task Renoncer_laisse_l_interrupteur_en_place()
    {
        _dialogs.Confirms = false;
        var screen = await ActivatedAsync();
        var item = Item(screen, "Spotify");
        var notified = 0;
        item.PropertyChanged += (_, _) => notified++;
        item.IsOn = false;
        await Wait.UntilAsync(() => _dialogs.Shown.Count == 1);
        Assert.True(item.IsOn);
        Assert.Equal(1, notified); // l'interrupteur affiché revient à sa position
        Assert.True(Startup.Entries.Single(e => e.Name == "Spotify").IsEnabled);
    }

    [Fact]
    public async Task Une_entree_protegee_est_grisee_avec_sa_raison()
    {
        var item = Item(await ActivatedAsync(), "SecurityHealthSystray");
        Assert.False(item.CanChange);
        Assert.Contains("sécurité de Windows", item.ProtectedReason, StringComparison.Ordinal);
        Assert.Null(item.Warning);
    }

    [Fact]
    public async Task Avertit_avant_de_desactiver_un_utilitaire_utile()
    {
        var screen = await ActivatedAsync();
        Assert.NotNull(Item(screen, "Realtek HD Audio Universal Service").Warning);
        Assert.Null(Item(screen, "Spotify").Warning);
        Assert.NotNull(screen.Items.Single(i => i.Entry.TargetMissing == true).MissingText);
    }

    [Fact]
    public async Task Liste_vide_et_liste_illisible_sont_deux_messages_differents()
    {
        Startup.Entries = [];
        var screen = await ActivatedAsync();
        Assert.Contains("Aucun programme", screen.Message, StringComparison.Ordinal);
        Startup.Error = new IOException("refus");
        await screen.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("n'a pas pu être lue", screen.Message, StringComparison.Ordinal);
        Assert.Single(_services.Errors);
    }

    private static StartupItem Item(StartupViewModel screen, string name) => screen.Items.Single(i => i.Name == name);

    private async Task<StartupViewModel> ActivatedAsync()
    {
        var screen = new StartupViewModel(Startup, Startup, _dialogs, _services);
        await screen.ActivateAsync();
        return screen;
    }
}
