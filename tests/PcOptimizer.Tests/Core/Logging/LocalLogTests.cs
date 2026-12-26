using System.IO;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.Tests.Core.Logging;

public sealed class LocalLogTests : IDisposable
{
    private readonly string _directory = Path.Join(Path.GetTempPath(), "pcopt-journal-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(@"Access to the path 'C:\Users\Léa\Documents\impôts 2025.pdf' is denied.", "Access to the path '[emplacement]")]
    [InlineData(@"'C:\Users\Zoé\Documents\Lettre d'avocat.pdf'", "'[emplacement]")]
    [InlineData(@"Fichier introuvable : D:\Photos\été.jpg", "Fichier introuvable : [emplacement]")]
    [InlineData(@"\\?\C:\Users\Léa\a.txt", "[emplacement]")]
    [InlineData(@"\\serveur\partage\dossier", "[emplacement]")]
    [InlineData("Erreur 5 : accès refusé (12:30)", "Erreur 5 : accès refusé (12:30)")]
    public void Retire_les_emplacements_des_messages(string message, string expected) =>
        Assert.Equal(expected, LocalLog.RemoveLocations(message));

    [Fact]
    public void Ecrit_l_erreur_et_sa_cause_sans_donnee_personnelle()
    {
        var log = new LocalLog(_directory);
        log.Error("Lecture", new InvalidOperationException("Échec", new IOException(@"'C:\Users\Léa\secret.txt'")));
        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory)));
        Assert.Contains("InvalidOperationException : Échec", text, StringComparison.Ordinal);
        Assert.Contains("IOException", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Léa", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Arrete_d_ecrire_au_dela_du_plafond()
    {
        var log = new LocalLog(_directory, maxFileBytes: 200);
        for (var i = 0; i < 20; i++)
        {
            log.Error("Lecture", new InvalidOperationException(new string('x', 150)));
        }

        Assert.InRange(new FileInfo(Assert.Single(Directory.GetFiles(_directory))).Length, 1, 600);
    }

    [Fact]
    public void N_echoue_jamais_meme_si_le_dossier_est_inutilisable()
    {
        Directory.CreateDirectory(_directory);
        var file = Path.Join(_directory, "fichier");
        File.WriteAllText(file, string.Empty);
        new LocalLog(Path.Join(file, "journaux")).Error("Lecture", new InvalidOperationException("Échec"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
