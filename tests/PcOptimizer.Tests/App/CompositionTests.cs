using PcOptimizer.App.Composition;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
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
    public void Chaque_ecran_livre_est_construit()
    {
        var fakes = new FakeServices();
        var shell = ShellFactory.Create(fakes.ToAppServices(), new AppSettingsService(fakes, fakes));
        Assert.Equal(Enum.GetValues<ScreenId>(), shell.Screens.Select(s => s.Id));
        Assert.All(shell.Screens, s => Assert.True(shell.CanNavigate(s.Id), s.Title));
    }
}
