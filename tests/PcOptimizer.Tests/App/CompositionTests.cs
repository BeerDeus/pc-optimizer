using PcOptimizer.App.Composition;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

/// <summary>Assemblage réel, sans rien exécuter : construire les services ne doit ni lire longuement ni écrire.</summary>
public class CompositionTests
{
    [Fact]
    public void Les_vrais_services_se_construisent()
    {
        // Journal fictif : le test n'écrit rien dans le vrai dossier de l'application.
        var services = AppServices.CreateDefault(new FakeServices());
        foreach (var property in typeof(AppServices).GetProperties())
        {
            Assert.True(property.GetValue(services) is not null, $"{property.Name} n'est pas construit.");
        }
    }

    [Fact]
    public void L_historique_promis_par_les_recapitulatifs_existe()
    {
        // « Vous pourrez annuler depuis l'Historique » serait un mensonge si l'écran était masqué.
        var recap = new RecapViewModel(Recaps.Reversible, new FakeServices());
        Assert.Contains("Historique", recap.ReversibilityText, StringComparison.Ordinal);
        Assert.True(FeatureSet.Delivered.Has(ScreenId.History));
    }

    [Fact]
    public void Chaque_ecran_livre_est_construit()
    {
        var fakes = new FakeServices();
        var shell = ShellFactory.Create(fakes.ToAppServices(), new AppSettingsService(fakes, fakes));
        Assert.Equal(Enum.GetValues<ScreenId>(), shell.Screens.Select(s => s.Id));
        Assert.All(shell.Screens, s => Assert.True(shell.CanNavigate(s.Id), s.Title));
    }
}
