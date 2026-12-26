using System.IO;
using PcOptimizer.Windows.FileSystem;

namespace PcOptimizer.Tests.Windows.FileSystem;

public class PinnedEntryTests
{
    [Fact]
    public void Supprime_un_fichier_en_lecture_seule_avec_accents()
    {
        using var temp = new TempFolder();
        var path = temp.File("été\\ça marche.txt");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        using (var entry = PinnedEntry.Open(path, PinOptions.ForDeletion | PinOptions.Exclusive))
        {
            Assert.Equal(path, entry.FinalPath, ignoreCase: true);
            entry.Delete();
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Un_lien_est_supprime_sans_toucher_sa_cible()
    {
        using var temp = new TempFolder();
        var kept = temp.File("cible\\précieux.txt");
        var link = temp.Junction("lien", temp.Combine("cible"));
        using (var entry = PinnedEntry.Open(link, PinOptions.ForDeletion))
        {
            Assert.True(entry.IsLink);
            Assert.Equal(link, entry.FinalPath, ignoreCase: true);
            entry.Delete();
        }

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Le_chemin_final_revele_une_junction_dans_un_parent()
    {
        using var temp = new TempFolder();
        var real = temp.File("cible\\précieux.txt");
        temp.Junction("lien", temp.Combine("cible"));
        using var entry = PinnedEntry.Open(temp.Combine("lien", "précieux.txt"), PinOptions.None);
        Assert.Equal(real, entry.FinalPath, ignoreCase: true);
    }

    [Fact]
    public void Un_dossier_non_vide_n_est_jamais_supprime()
    {
        using var temp = new TempFolder();
        var file = temp.File("dossier\\a.txt");
        using (var entry = PinnedEntry.Open(temp.Combine("dossier"), PinOptions.ForDeletion))
        {
            Assert.Throws<IOException>(entry.Delete);
        }

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Un_fichier_utilise_est_refuse()
    {
        using var temp = new TempFolder();
        var path = temp.File("ouvert.txt");
        using var user = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Assert.Throws<IOException>(() => PinnedEntry.Open(path, PinOptions.ForDeletion | PinOptions.Exclusive).Dispose());
    }

    [Fact]
    public void Chemin_tres_long_accepte()
    {
        using var temp = new TempFolder();
        var relative = string.Join('\\', Enumerable.Repeat(new string('d', 60), 6)) + "\\fin.txt";
        var path = temp.Combine(relative);
        Directory.CreateDirectory(ExtendedPath.Add(Path.GetDirectoryName(path)!));
        File.WriteAllText(ExtendedPath.Add(path), "x");
        using (var entry = PinnedEntry.Open(path, PinOptions.ForDeletion))
        {
            Assert.True(entry.FinalPath.Length > 260);
            entry.Delete();
        }

        Assert.False(File.Exists(ExtendedPath.Add(path)));
    }

    [Fact]
    public void Un_fichier_absent_est_signale() =>
        Assert.Throws<FileNotFoundException>(() => PinnedEntry.Open(@"C:\pcopt-inexistant\x", PinOptions.None).Dispose());
}
