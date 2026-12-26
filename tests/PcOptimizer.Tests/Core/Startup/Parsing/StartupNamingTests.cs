using PcOptimizer.Core.Startup;
using PcOptimizer.Core.Startup.Parsing;

namespace PcOptimizer.Tests.Core.Startup.Parsing;

public class StartupNamingTests
{
    private static readonly StartupCommand App = new(@"C:\App\app.exe", false, null);

    [Theory]
    [InlineData("Mon application", "Produit", "Mon application")]
    [InlineData("  Mon\r\n application\0 ", null, "Mon application")]
    [InlineData(" ", "Produit", "Produit")]
    [InlineData(null, null, "AppAutoStart")]
    public void Nom_donne_par_le_programme_sinon_nom_d_origine(string? description, string? product, string expected)
    {
        Assert.Equal(expected, StartupNaming.Choose("AppAutoStart", description, product, App));
    }

    [Fact]
    public void Programme_generique_garde_le_nom_d_origine()
    {
        Assert.Equal("Discord", StartupNaming.Choose(
            "Discord", "Update", "Update", App with { ExecutablePath = @"C:\Users\Zoé\AppData\Local\Discord\Update.exe" }));
        Assert.Equal("Sauvegarde", StartupNaming.Choose(
            "Sauvegarde", "Interpréteur de commandes Windows", null, new StartupCommand(@"C:\Windows\System32\cmd.exe", null, "cmd")));
    }

    [Theory]
    [InlineData("Microsoft.WindowsTerminal_1.18.0.0_x64__8wekyb3d8bbwe", "Microsoft.WindowsTerminal_8wekyb3d8bbwe")]
    [InlineData("App_1.0.0.0_neutral_split.scale-100_abc", "App_abc")]
    [InlineData("App_abc", null)]
    [InlineData("", null)]
    public void Famille_de_paquet(string fullName, string? expected)
    {
        Assert.Equal(expected, StartupNaming.PackageFamily(fullName));
    }

    [Theory]
    [InlineData("Microsoft.WindowsTerminal_8wekyb3d8bbwe", "WindowsTerminal")]
    [InlineData("MSTeams_8wekyb3d8bbwe", "MSTeams")]
    [InlineData("Sans", "Sans")]
    [InlineData("Point._x", "Point.")]
    public void Nom_de_secours_d_un_paquet(string family, string expected)
    {
        Assert.Equal(expected, StartupNaming.PackageFallback(family));
    }

    [Theory]
    [InlineData(StartupSource.RegistryUser, "Mon app", false)]
    [InlineData(StartupSource.RegistryMachine, "a|b", true)]
    [InlineData(StartupSource.RegistryMachine32, "Été", true)]
    [InlineData(StartupSource.FolderUser, "x.lnk", false)]
    [InlineData(StartupSource.FolderMachine, "x.lnk", true)]
    [InlineData(StartupSource.PackagedApp, @"p\t", false)]
    [InlineData(StartupSource.ScheduledTask, @"\Dossier\tâche", true)]
    public void Identifiant_aller_retour(StartupSource source, string name, bool machine)
    {
        Assert.True(StartupEntryId.TryParse(StartupEntryId.Create(source, name), out var readSource, out var readName));
        Assert.Equal(source, readSource);
        Assert.Equal(name, readName);
        Assert.Equal(machine, StartupEntryId.IsMachineWide(source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("RegistryUser")]
    [InlineData("RegistryUser|")]
    [InlineData("|x")]
    [InlineData("registryuser|x")]
    [InlineData("0|x")]
    [InlineData("RegistryUser, FolderUser|x")]
    public void Identifiant_invalide_refuse(string? id)
    {
        Assert.False(StartupEntryId.TryParse(id, out _, out _));
    }
}
