using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Tests.Core.Cleaning;
using PcOptimizer.Windows.FileSystem;

namespace PcOptimizer.Tests.Windows.Cleaning;

/// <summary>Vraies suppressions, uniquement dans le PC fictif de <see cref="FakePc"/>.</summary>
public class RealCleanupTests
{
    [Fact]
    public void Supprime_les_vieux_temporaires_et_garde_les_recents()
    {
        using var pc = new FakePc();
        var accents = pc.TempFile(@"été\ça marche – œuvre.tmp", "12345");
        var readOnly = pc.TempFile("lecture seule.tmp", "123");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        FakePc.MakeOld(pc.Temp);
        var recent = pc.TempFile("récent.tmp");
        var extracted = pc.TempFile("extrait.tmp");
        FakePc.SetDates(extracted, DateTime.UtcNow.AddYears(-3), alsoChangeTime: false);

        var measure = pc.Engine.Measure(CleanupCategoryId.UserTemp, null, null, default);
        Assert.Equal((8, 2), (measure.Bytes, measure.Files));
        var run = Clean(pc, CleanupCategoryId.UserTemp);
        Assert.Equal((8, 2, 1), (run.FreedBytes, run.DeletedFiles, run.DeletedFolders));
        Assert.Empty(run.Skipped);
        Assert.True(run.IsVerified);
        Assert.False(Directory.Exists(Path.GetDirectoryName(accents)));
        Assert.True(File.Exists(recent) && File.Exists(extracted));
        Assert.True(Directory.Exists(pc.Temp));
    }

    [Fact]
    public void Un_installateur_en_cours_qui_remet_d_anciennes_dates_est_epargne()
    {
        using var pc = new FakePc();
        var date = DateTime.UtcNow.AddYears(-2);
        var library = pc.TempFile(@"nsA1B2.tmp\setup.dll");
        FakePc.SetDates(library, date, alsoChangeTime: false);

        // Pire cas : le dossier aussi a retrouvé ses dates d'origine.
        FakePc.SetDates(Path.GetDirectoryName(library)!, date, alsoChangeTime: false);
        Assert.Equal(0, pc.Engine.Measure(CleanupCategoryId.UserTemp, null, null, default).Files);
        Assert.Equal(0, Clean(pc, CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.True(File.Exists(library));
    }

    [Fact]
    public void Un_vieux_fichier_renomme_aujourd_hui_dans_Temp_est_epargne()
    {
        using var pc = new FakePc();
        var original = pc.TempFile("ancien nom.tmp");
        FakePc.MakeOld(pc.Temp);
        var renamed = Path.Combine(pc.Temp, "nouveau nom.tmp");
        File.Move(original, renamed);
        Assert.Equal(0, Clean(pc, CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.True(File.Exists(renamed));
    }

    [Fact]
    public void Le_dossier_d_extraction_NET_est_conserve()
    {
        using var pc = new FakePc();
        var library = pc.TempFile(@".net\PCOptimizer\abc\wpfgfx_cor3.dll");
        FakePc.MakeOld(pc.Temp);
        var run = Clean(pc, CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles);
        Assert.Empty(run.Skipped);
        Assert.True(File.Exists(library));
    }

    [Fact]
    public void Lister_un_dossier_rend_son_chemin_reel_et_refuse_un_lien()
    {
        using var pc = new FakePc();
        var target = pc.Folder.Folder(@"Données\été");
        pc.Folder.File(@"Données\été\a.txt");
        var link = pc.Folder.Junction("lien", pc.Folder.Combine("Données"));
        var listed = pc.Files.List(Path.Combine(link, "été"));
        Assert.Equal(target, listed.FinalPath, ignoreCase: true);
        Assert.Equal("a.txt", Assert.Single(listed.Entries).Name);
        Assert.Throws<IOException>(() => pc.Files.List(link));
        Assert.True(Assert.Single(pc.Files.List(pc.Folder.Path).Entries, e => e.Name == "lien").IsLink);
    }

    [Fact]
    public void Supprime_un_chemin_tres_long()
    {
        using var pc = new FakePc();
        var top = Path.Combine(pc.Temp, new string('d', 60));
        var path = FakePc.Write(Path.Combine([top, .. Enumerable.Repeat(new string('d', 60), 5), "fin.tmp"]));
        Assert.True(path.Length > 260);
        FakePc.MakeOld(pc.Temp);
        Assert.Equal(1, Clean(pc, CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.False(Directory.Exists(ExtendedPath.Add(top)));
    }

    [Fact]
    public void Une_junction_vers_des_documents_n_est_jamais_suivie()
    {
        using var pc = new FakePc();
        var document = pc.Folder.File(@"Users\Zoé\Documents\thèse.docx");
        FakePc.MakeOld(Path.GetDirectoryName(document)!);
        var link = pc.Folder.Junction(@"Users\Zoé\AppData\Local\Temp\piège", Path.GetDirectoryName(document)!);
        FakePc.SetDates(link, DateTime.UtcNow.AddDays(-30), alsoChangeTime: true);
        var run = Clean(pc, CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles + run.DeletedFolders);
        Assert.Equal(1, run.Skipped[SkipReason.Link]);
        Assert.True(File.Exists(document));
        Assert.True(Directory.Exists(link));
    }

    [Fact]
    public void Un_dossier_remplace_par_une_junction_pendant_le_nettoyage_n_atteint_pas_les_documents()
    {
        using var pc = new FakePc();
        var document = pc.Folder.File(@"Users\Zoé\Documents\a.tmp", "irremplaçable");
        pc.TempFile(@"sous\a.tmp");
        FakePc.MakeOld(Path.GetDirectoryName(document)!);
        FakePc.MakeOld(pc.Temp);
        var files = new SwappingFileSystem(pc.Files, path =>
        {
            // L'attaque : « sous » a déjà été listé, il devient un lien juste avant l'ouverture de « sous\a.tmp ».
            if (path.EndsWith(@"\sous\a.tmp", StringComparison.Ordinal))
            {
                Directory.Move(Path.Combine(pc.Temp, "sous"), pc.Folder.Combine("déplacé"));
                pc.Folder.Junction(@"Users\Zoé\AppData\Local\Temp\sous", Path.GetDirectoryName(document)!);
            }
        });
        var run = pc.CreateEngine(files).Clean(CleanupCategoryId.UserTemp, null, null, default);
        Assert.True(files.HasSwapped);
        Assert.Equal(0, run.DeletedFiles);
        Assert.Equal(1, run.Skipped[SkipReason.Changed]);
        Assert.Equal("irremplaçable", File.ReadAllText(document));
    }

    [Fact]
    public void Windows_old_est_supprime_et_les_cibles_de_ses_liens_restent()
    {
        using var pc = new FakePc();
        var document = pc.Folder.File(@"Users\Zoé\Documents\thèse.docx");
        pc.Folder.File(@"Windows.old\Windows\System32\a.dll", "12345");
        pc.Folder.File(@"Windows.old\Users\Paul\Documents\ancien.txt", "123");
        pc.Folder.Junction(@"Windows.old\Documents and Settings", Path.GetDirectoryName(document)!);
        var cleaner = new WindowsOldCleaner(pc.Engine, pc.Files, pc, new FakePrivileges());

        var measure = cleaner.Measure(null, default);
        Assert.Equal((8L, 1, 3L), (measure.Bytes, measure.PersonalFileCount, measure.PersonalFileBytes));
        Assert.Equal(ElevatedStatus.Failed, cleaner.Clean(0, null, default).Status);
        Assert.True(Directory.Exists(pc.Folder.Combine("Windows.old")));

        var response = cleaner.Clean(1, null, default);
        Assert.Equal((ElevatedStatus.Succeeded, 8L), (response.Status, response.FreedBytes));
        Assert.False(Directory.Exists(pc.Folder.Combine("Windows.old")));
        Assert.True(File.Exists(document));
    }

    [Fact]
    public void Windows_old_qui_est_une_junction_est_refuse()
    {
        using var pc = new FakePc();
        var document = pc.Folder.File(@"Users\Zoé\Documents\thèse.docx");
        var link = pc.Folder.Junction("Windows.old", Path.GetDirectoryName(document)!);
        Assert.Equal(1, Clean(pc, CleanupCategoryId.WindowsOld).Skipped[SkipReason.Relocated]);
        Assert.True(Directory.Exists(link) && File.Exists(document));
    }

    [Fact]
    public void Un_fichier_utilise_est_laisse_en_place_et_compte()
    {
        using var pc = new FakePc();
        var used = pc.TempFile("ouvert.tmp");
        pc.TempFile("libre.tmp");
        FakePc.MakeOld(pc.Temp);
        using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var run = Clean(pc, CleanupCategoryId.UserTemp);
            Assert.Equal(1, run.DeletedFiles);
            Assert.Equal(1, run.Skipped[SkipReason.InUse]);
            Assert.True(run.IsVerified);
        }

        Assert.True(File.Exists(used));
    }

    [Fact]
    public void Les_deux_noms_d_un_fichier_ne_sont_comptes_qu_une_fois()
    {
        using var pc = new FakePc();
        var file = pc.Folder.File(@"Windows.old\a.dll", "12345");
        var outside = pc.Folder.File(@"Données\partagé.bin", "1234567");
        HardLink(pc.Folder.Combine("Windows.old", "b.dll"), file);
        HardLink(pc.Folder.Combine("Windows.old", "c.bin"), outside);
        Assert.Equal(5, pc.Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).Bytes);
        var run = Clean(pc, CleanupCategoryId.WindowsOld);
        Assert.Equal((5, 3), (run.FreedBytes, run.DeletedFiles));
        Assert.Equal("1234567", File.ReadAllText(outside));
    }

    [Fact]
    public void Seul_le_cache_du_navigateur_est_supprime()
    {
        using var pc = new FakePc();
        const string profile = @"Users\Zoé\AppData\Local\Google\Chrome\User Data\Default";
        var login = pc.Folder.File(profile + @"\Login Data");
        var cache = pc.Folder.File(profile + @"\Cache\Cache_Data\f_000001");
        var trap = pc.Folder.File(profile + @"\Cache\Cookies");
        Assert.Equal(1, Clean(pc, CleanupCategoryId.BrowserCache).DeletedFiles);
        Assert.False(File.Exists(cache));
        Assert.True(File.Exists(login) && File.Exists(trap));
    }

    private static CleanupRun Clean(FakePc pc, CleanupCategoryId category) => pc.Engine.Clean(category, null, null, default);

    private static void HardLink(string link, string existing)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /H \"{link}\" \"{existing}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>Vrai système de fichiers, avec un échange déclenché juste avant une ouverture.</summary>
    private sealed class SwappingFileSystem(ICleanupFileSystem inner, Action<string> beforeOpen) : ICleanupFileSystem
    {
        public bool HasSwapped { get; private set; }

        public CleanupFolder List(string directory) => inner.List(directory);

        public CleanupEntry? Find(string path) => inner.Find(path);

        public ICleanupHandle Open(string path, CleanupAccess access)
        {
            if (!HasSwapped)
            {
                beforeOpen(path);
                HasSwapped = path.EndsWith(@"\sous\a.tmp", StringComparison.Ordinal);
            }

            return inner.Open(path, access);
        }
    }
}
