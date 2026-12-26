using PcOptimizer.Core.Scanning;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Scanning;

public class FileAdvisorTests
{
    private readonly FileAdvisor _advisor = new(new FakeLocations());

    [Theory]
    [InlineData(@"C:\Windows\System32\ntoskrnl.exe", "Fichier de Windows : à ne pas toucher")]
    [InlineData(@"c:\windows\explorer.exe", "Fichier de Windows : à ne pas toucher")]
    [InlineData(@"D:\Windows\explorer.exe", "Fichier de Windows : à ne pas toucher")]
    [InlineData(@"C:\hiberfil.sys", "Fichier de mise en veille prolongée : voir Nettoyage")]
    [InlineData(@"D:\pagefile.sys", "Mémoire virtuelle de Windows : à ne pas toucher")]
    [InlineData(@"C:\swapfile.sys", "Mémoire virtuelle de Windows : à ne pas toucher")]
    [InlineData(@"C:\Windows\WinSxS\amd64_x\a.dll", "Composants de Windows : voir Nettoyage, ne rien supprimer à la main")]
    [InlineData(@"C:\Windows\SoftwareDistribution\Download\a", "Téléchargements de Windows Update : voir Nettoyage")]
    [InlineData(@"C:\Windows\Installer\a.msi", "Sert à réparer ou désinstaller vos programmes : à ne pas toucher")]
    [InlineData(@"C:\Windows.old\Users\a", "Ancienne version de Windows : voir Nettoyage")]
    [InlineData(@"C:\Windows.old.000", "Ancienne version de Windows : voir Nettoyage")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5\a", "Corbeille : voir Nettoyage")]
    [InlineData(@"C:\System Volume Information\x", "Points de restauration de Windows : à ne pas toucher")]
    [InlineData(@"C:\Recovery\x", "Fichier de Windows : à ne pas toucher")]
    [InlineData(@"C:\Users\Zoé\NTUSER.DAT", "Réglages de votre session Windows : à ne pas toucher")]
    public void Les_elements_de_Windows_sont_signales(string path, string advice)
    {
        Assert.Equal(new FileAdvice(true, advice), _advisor.Advise(path));
        Assert.True(_advisor.IsExcludedFromDuplicates(path));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Jeu\data.pak", "Programmes installés : à désinstaller depuis les Paramètres de Windows")]
    [InlineData(@"D:\Program Files (x86)\Jeu", "Programmes installés : à désinstaller depuis les Paramètres de Windows")]
    [InlineData(@"C:\ProgramData\x", "Données de vos programmes : ne rien supprimer à la main")]
    [InlineData(@"C:\Users\Zoé\AppData\Roaming\x", "Données de vos programmes : ne rien supprimer à la main")]
    [InlineData(@"C:\Users\Zoé\AppData\LocalLow\x", "Données de vos programmes : ne rien supprimer à la main")]
    [InlineData(@"C:\Users\Zoé\AppData\Local\Temp\x", "Fichiers temporaires : voir Nettoyage")]
    [InlineData(@"C:\Users\Zoé\AppData\Local\PCOptimizer\journal", "Fichier de PC Optimizer")]
    [InlineData(@"C:\Outils\PCOptimizer.exe", "Fichier de PC Optimizer")]
    [InlineData(@"C:\Users\Paul\Documents\a", "Appartient à une autre session de ce PC")]
    public void Les_programmes_et_leurs_donnees_ont_un_conseil_sans_etre_du_systeme(string path, string advice)
    {
        Assert.Equal(new FileAdvice(false, advice), _advisor.Advise(path));
        Assert.True(_advisor.IsExcludedFromDuplicates(path));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Zoé")]
    [InlineData(@"C:\Users\Zoé\Vidéos\film.mkv")]
    [InlineData(@"C:\Users\Public\Videos\film.mkv")]
    [InlineData(@"C:\Windows2\x")]
    [InlineData(@"D:\Jeux\x")]
    [InlineData(@"C:\nom refusé ailleurs. ")]
    [InlineData("incompréhensible")]
    public void Les_fichiers_personnels_n_ont_pas_de_conseil(string path)
    {
        Assert.Same(FileAdvice.None, _advisor.Advise(path));
        Assert.False(_advisor.IsExcludedFromDuplicates(path));
    }

    [Fact]
    public void Un_dossier_est_appele_dossier()
    {
        Assert.Equal("Dossier de Windows : à ne pas toucher", _advisor.Advise(@"C:\Windows", isFolder: true).Text);
        Assert.Same(FileAdvice.None, _advisor.Advise(@"C:\Users\Zoé\pagefile.sys", isFolder: true));
    }
}
