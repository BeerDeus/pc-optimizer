using System.IO;
using System.Text;
using PcOptimizer.Core.Settings;
using PcOptimizer.Tests.Core.History;

namespace PcOptimizer.Tests.Core.Settings;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly CoreTempFolder _folder = new();

    private string FilePath => _folder.File("reglages.json");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Sans_fichier_les_reglages_sont_ceux_par_defaut()
    {
        Assert.Equal(new AppSettings(), new JsonSettingsStore(FilePath).Load());
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Les_reglages_sont_relus_a_l_identique_et_le_dossier_est_cree()
    {
        var path = Path.Combine(_folder.Root, "a", "b", "reglages.json");
        var settings = new AppSettings
        {
            Theme = AppTheme.Dark, ReduceMotion = true, OldFileMonths = 24, LargeFileMegabytes = 250, RestorePointByDefault = false,
        };
        new JsonSettingsStore(path).Save(settings);
        Assert.Equal(settings, new JsonSettingsStore(path).Load());
    }

    [Fact]
    public void Un_nouvel_enregistrement_remplace_le_precedent_sans_laisser_de_fichier_temporaire()
    {
        var store = new JsonSettingsStore(FilePath);
        store.Save(new() { OldFileMonths = 6 });
        store.Save(new() { OldFileMonths = 9 });
        Assert.Equal(9, store.Load().OldFileMonths);
        Assert.Equal([FilePath], Directory.GetFiles(_folder.Root));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"theme\": \"dark\"")]
    [InlineData("{ \"theme\": \"violet\" }")]
    [InlineData("{ \"oldFileMonths\": \"beaucoup\" }")]
    [InlineData("\0\0\0\0")]
    public void Un_fichier_abime_donne_les_reglages_par_defaut(string content)
    {
        File.WriteAllText(FilePath, content, Encoding.UTF8);
        Assert.Equal(new AppSettings(), new JsonSettingsStore(FilePath).Load());
    }

    [Theory]
    [InlineData(-5, 1, -1, 10)]
    [InlineData(0, 1, 0, 10)]
    [InlineData(9999, 120, int.MaxValue, 100_000)]
    [InlineData(18, 18, 500, 500)]
    public void Les_valeurs_hors_bornes_sont_corrigees(int months, int expectedMonths, int size, int expectedSize)
    {
        File.WriteAllText(FilePath, $$"""{ "theme": 42, "oldFileMonths": {{months}}, "largeFileMegabytes": {{size}}, "inconnu": 1 }""");
        var settings = new JsonSettingsStore(FilePath).Load();
        Assert.Equal((AppTheme.System, expectedMonths, expectedSize), (settings.Theme, settings.OldFileMonths, settings.LargeFileMegabytes));
    }

    [Fact]
    public void Un_echec_d_ecriture_laisse_l_ancien_etat_intact_et_ne_laisse_rien_trainer()
    {
        // Un dossier occupe l'emplacement du fichier : le remplacement final échoue sur tous les systèmes.
        Directory.CreateDirectory(FilePath);
        var exception = Record.Exception(() => new JsonSettingsStore(FilePath).Save(new()));
        Assert.True(exception is IOException or UnauthorizedAccessException, exception?.ToString());
        Assert.Empty(Directory.GetFiles(_folder.Root));
        Assert.Equal(new AppSettings(), new JsonSettingsStore(FilePath).Load());
    }

    [Fact]
    public async Task Des_enregistrements_simultanes_donnent_toujours_un_fichier_lisible()
    {
        var store = new JsonSettingsStore(FilePath);
        await Task.WhenAll(Enumerable.Range(1, 40).Select(i => Task.Run(() => store.Save(new() { OldFileMonths = i }))));
        Assert.InRange(store.Load().OldFileMonths, 1, 40);
        Assert.Single(Directory.GetFiles(_folder.Root));
    }
}
