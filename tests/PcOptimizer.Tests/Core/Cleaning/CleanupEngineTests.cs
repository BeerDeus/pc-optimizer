using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Cleaning;

public class CleanupEngineTests
{
    private const string Temp = @"C:\Users\Zoé\AppData\Local\Temp";
    private const string OldWindows = @"C:\Windows.old";

    private readonly FakeCleanupFileSystem _files = new();
    private readonly FakeResolver _resolver = new();

    private static DateTimeOffset Recent => FakeCleanupFileSystem.Now.AddDays(-1);

    private TimeSpan _uptime = TimeSpan.FromHours(5);

    private CleanupEngine Engine
    {
        get
        {
            var locations = new FakeLocations();
            return new(_files, new PathGuard(locations, _resolver), locations, new FixedTime(FakeCleanupFileSystem.Now), () => _uptime);
        }
    }

    [Fact]
    public void Supprime_les_vieux_temporaires_et_les_dossiers_vides()
    {
        _files.File(Temp + @"\a.tmp", 10);
        _files.File(Temp + @"\sous\dossier\été.tmp", 20);
        var measure = Engine.Measure(CleanupCategoryId.UserTemp, null, null, default);
        Assert.Equal((30, 2), (measure.Bytes, measure.Files));
        Assert.True(_files.Exists(Temp + @"\a.tmp"), "La mesure ne doit rien supprimer.");

        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal((30, 2, 2), (run.FreedBytes, run.DeletedFiles, run.DeletedFolders));
        Assert.True(run.IsVerified);
        Assert.Empty(run.Skipped);
        Assert.False(_files.Exists(Temp + @"\sous"));
        Assert.True(_files.Exists(Temp), "Le dossier Temp lui-même est conservé.");
    }

    [Fact]
    public void Conserve_ce_qui_a_ete_cree_ou_modifie_depuis_moins_de_7_jours()
    {
        _files.File(Temp + @"\recent.tmp", date: Recent);
        _files.File(Temp + @"\cree-hier.tmp").Created = Recent;
        _files.File(Temp + @"\modifie-hier.tmp").LastWrite = Recent;
        _files.File(Temp + @"\limite.tmp", date: FakeCleanupFileSystem.Now.AddDays(-7));
        _files.Folder(Temp + @"\dossier-recent").Created = Recent;
        _files.File(Temp + @"\ancien\recent.tmp", date: Recent);
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles + run.DeletedFolders);
        Assert.Empty(run.Skipped);
        Assert.True(_files.Exists(Temp + @"\ancien"));
        Assert.True(_files.Exists(Temp + @"\dossier-recent"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Un_vieux_fichier_pose_aujourd_hui_par_un_installateur_est_epargne(bool isFolderOld)
    {
        // Installateur en cours : dossier créé à l'instant, contenu avec ses dates d'origine restaurées.
        var folder = _files.Folder(Temp + @"\nsA1B2.tmp");
        if (!isFolderOld)
        {
            folder.Created = folder.LastWrite = FakeCleanupFileSystem.Now.AddMinutes(-5);
        }

        folder.Changed = FakeCleanupFileSystem.Now.AddMinutes(-5);
        _files.File(Temp + @"\nsA1B2.tmp\setup.dll").Changed = isFolderOld ? FakeCleanupFileSystem.Now.AddMinutes(-5) : FakeCleanupFileSystem.Old;
        Assert.Equal(0, Engine.Measure(CleanupCategoryId.UserTemp, null, null, default).Files);
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles + run.DeletedFolders);
        Assert.Empty(run.Skipped);
        Assert.True(run.IsVerified);
    }

    [Fact]
    public void Le_changement_note_par_NTFS_compte_autant_que_les_dates_affichees()
    {
        _files.File(Temp + @"\pose-hier.tmp").Changed = Recent;
        _files.File(Temp + @"\inconnu.tmp").Changed = null;
        _files.File(Temp + @"\ancien.tmp", 4);
        Assert.Equal(4, Engine.Measure(CleanupCategoryId.UserTemp, null, null, default).Bytes);
        Assert.Equal(1, Clean(CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.True(_files.Exists(Temp + @"\pose-hier.tmp") && _files.Exists(Temp + @"\inconnu.tmp"));
    }

    [Fact]
    public void Un_vieux_dossier_deplace_hier_dans_Temp_n_est_pas_ouvert()
    {
        _files.File(Temp + @"\apporté\a.txt");
        _files[Temp + @"\apporté"].Changed = Recent;
        Assert.Equal(0, Clean(CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.DoesNotContain(Temp + @"\apporté", _files.Listed);
    }

    [Fact]
    public void Un_dossier_actif_garde_ses_fichiers_recents_mais_perd_les_anciens()
    {
        _files.File(Temp + @"\appli\vieux.log", 6);
        _files.File(Temp + @"\appli\neuf.log", date: Recent);
        _files[Temp + @"\appli"].LastWrite = Recent;
        _files[Temp + @"\appli"].Changed = Recent;
        Assert.Equal(6, Clean(CleanupCategoryId.UserTemp).FreedBytes);
        Assert.True(_files.Exists(Temp + @"\appli\neuf.log"));
    }

    [Fact]
    public void Tout_ce_qui_date_d_apres_le_demarrage_est_epargne()
    {
        _uptime = TimeSpan.FromDays(40);
        _files.File(Temp + @"\pendant.tmp");
        _files.File(Temp + @"\avant.tmp", 3, FakeCleanupFileSystem.Now.AddDays(-50));
        Assert.Equal(3, Clean(CleanupCategoryId.UserTemp).FreedBytes);
        Assert.True(_files.Exists(Temp + @"\pendant.tmp"));
    }

    [Theory]
    [InlineData(CleanupCategoryId.UserTemp, Temp)]
    [InlineData(CleanupCategoryId.WindowsTemp, @"C:\Windows\Temp")]
    public void Les_DLL_extraites_par_les_programmes_NET_sont_conservees_sans_etre_signalees(CleanupCategoryId category, string temp)
    {
        var dll = temp + @"\.net\PCOptimizer\abc\wpfgfx_cor3.dll";
        _files.File(dll);
        _files.File(temp + @"\autre\.net\x.tmp", 2);
        Assert.Equal(1, Engine.Measure(category, null, null, default).Files);
        var run = Clean(category);
        Assert.Equal((2, 1), (run.FreedBytes, run.DeletedFiles));
        Assert.Empty(run.Skipped);
        Assert.True(_files.Exists(dll));
    }

    [Fact]
    public void Un_element_de_nature_inconnue_n_est_ni_parcouru_ni_supprime()
    {
        _files.Folder(OldWindows + @"\mystère").IsUnidentified = true;
        var run = Clean(CleanupCategoryId.WindowsOld);
        Assert.Equal(1, run.Skipped[SkipReason.Unreadable]);
        Assert.True(_files.Exists(OldWindows + @"\mystère"));
        Assert.True(Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).IsIncomplete);
    }

    [Fact]
    public void Un_dossier_liste_a_travers_un_lien_n_est_pas_compte()
    {
        _files.File(Temp + @"\sous\a.tmp");
        _files[Temp + @"\sous"].FinalPath = @"C:\Users\Zoé\Documents";
        var measure = Engine.Measure(CleanupCategoryId.UserTemp, null, null, default);
        Assert.Equal((0, 1), (measure.Files, measure.Skipped[SkipReason.Relocated]));
        Assert.Equal(0, Clean(CleanupCategoryId.UserTemp).DeletedFiles);
    }

    [Fact]
    public void Un_fichier_utilise_ou_refuse_est_ignore_compte_et_n_arrete_rien()
    {
        _files.File(Temp + @"\1\ouvert.tmp").IsLocked = true;
        _files.File(Temp + @"\2\refuse.tmp").IsDenied = true;
        _files.Folder(Temp + @"\3").IsDenied = true;
        _files.File(Temp + @"\4\ok.tmp", 7);
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal((7, 1), (run.FreedBytes, run.DeletedFiles));
        Assert.Equal(1, run.Skipped[SkipReason.InUse]);
        Assert.Equal(2, run.Skipped[SkipReason.Denied]);
        Assert.True(run.IsVerified);
        Assert.True(_files.Exists(Temp + @"\1\ouvert.tmp"));
    }

    [Fact]
    public void Un_lien_dans_Temp_est_laisse_en_place_sans_etre_suivi()
    {
        _files.Link(Temp + @"\piège");
        _files.File(Temp + @"\ok.tmp");
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal(1, run.Skipped[SkipReason.Link]);
        Assert.True(_files.Exists(Temp + @"\piège"));
        Assert.DoesNotContain(Temp + @"\piège", _files.Opened);
    }

    [Fact]
    public void Un_lien_dans_Windows_old_est_retire_sans_toucher_sa_cible()
    {
        _files.File(@"C:\Users\Zoé\Documents\thèse.docx");
        _files.Link(OldWindows + @"\Documents and Settings");
        _files.File(OldWindows + @"\Windows\a.dll", 5, Recent);
        var run = Clean(CleanupCategoryId.WindowsOld);
        Assert.False(_files.Exists(OldWindows));
        Assert.True(_files.Exists(@"C:\Users\Zoé\Documents\thèse.docx"));
        Assert.Equal(5, run.FreedBytes);
        Assert.True(run.IsVerified);
    }

    [Fact]
    public void Windows_old_qui_est_un_lien_est_refuse()
    {
        _files.Link(OldWindows);
        var run = Clean(CleanupCategoryId.WindowsOld);
        Assert.Equal(1, run.Skipped[SkipReason.Relocated]);
        Assert.True(_files.Exists(OldWindows));
        Assert.Empty(_files.Opened);
    }

    [Fact]
    public void Un_element_remplace_entre_la_liste_et_la_suppression_est_epargne()
    {
        var swapped = _files.File(Temp + @"\a.tmp");
        _files.File(Temp + @"\b.tmp");
        _files.File(Temp + @"\c.tmp");
        _files.BeforeOpen = path =>
        {
            if (path.EndsWith("a.tmp", StringComparison.Ordinal))
            {
                // Un dossier parent est devenu une junction : le handle désigne un document.
                swapped.FinalPath = @"C:\Users\Zoé\Documents\a.tmp";
            }
            else if (path.EndsWith("b.tmp", StringComparison.Ordinal))
            {
                _files.Link(path);
            }
            else if (path.EndsWith("c.tmp", StringComparison.Ordinal))
            {
                _files[path].LastWrite = FakeCleanupFileSystem.Now;
            }
        };
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles);
        Assert.Equal(3, run.Skipped[SkipReason.Changed]);
        Assert.True(_files.Exists(Temp + @"\a.tmp") && _files.Exists(Temp + @"\b.tmp") && _files.Exists(Temp + @"\c.tmp"));
    }

    [Fact]
    public void Un_handle_qui_designe_une_autre_cible_autorisee_est_aussi_refuse()
    {
        _files.File(Temp + @"\a.tmp").FinalPath = Temp + @"\autre.tmp";
        Assert.Equal(1, Clean(CleanupCategoryId.UserTemp).Skipped[SkipReason.Changed]);
    }

    [Fact]
    public void Un_fichier_disparu_entre_temps_n_est_pas_une_erreur()
    {
        _files.File(Temp + @"\a.tmp");
        _files.BeforeOpen = _files.Remove;
        var run = Clean(CleanupCategoryId.UserTemp);
        Assert.Equal(0, run.DeletedFiles);
        Assert.Empty(run.Skipped);
    }

    [Fact]
    public void Un_fichier_en_ligne_n_est_jamais_ouvert()
    {
        _files.File(Temp + @"\nuage.docx").IsCloudOnly = true;
        _files.Folder(Temp + @"\dossier en ligne").IsCloudOnly = true;
        Assert.Equal(0, Engine.Measure(CleanupCategoryId.UserTemp, null, null, default).Files);
        Assert.Equal(2, Clean(CleanupCategoryId.UserTemp).Skipped[SkipReason.Online]);
        Assert.Empty(_files.Opened);
    }

    [Fact]
    public void Une_donnee_personnelle_de_navigateur_n_est_ni_ouverte_ni_comptee()
    {
        const string profile = @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default";
        _files.File(profile + @"\Login Data");
        _files.File(profile + @"\Cache\Login Data");
        _files.File(profile + @"\Cache\Cache_Data\f_1", 50, Recent);
        var run = Clean(CleanupCategoryId.BrowserCache);
        Assert.Equal(50, run.FreedBytes);
        Assert.Equal(1, run.Skipped[SkipReason.Protected]);
        Assert.True(_files.Exists(profile + @"\Login Data"));
        Assert.True(_files.Exists(profile + @"\Cache\Login Data"));
        Assert.DoesNotContain(_files.Opened, p => p.Contains("Login", StringComparison.Ordinal));
    }

    [Fact]
    public void Un_cache_imbrique_n_est_compte_qu_une_fois()
    {
        const string opera = @"C:\Users\Zoé\AppData\Local\Opera Software\Opera Stable";
        _files.File(opera + @"\Cache\Cache\f_1", 40);
        Assert.Equal(40, Engine.Measure(CleanupCategoryId.BrowserCache, null, null, default).Bytes);
        Assert.Equal(40, Clean(CleanupCategoryId.BrowserCache).FreedBytes);
    }

    [Fact]
    public void Seules_les_miniatures_sont_prises_dans_leur_dossier()
    {
        const string explorer = @"C:\Users\Zoé\AppData\Local\Microsoft\Windows\Explorer";
        _files.File(explorer + @"\thumbcache_256.db", 9, Recent);
        _files.File(explorer + @"\iconcache_16.db", 1, Recent);
        _files.File(explorer + @"\autre.db");
        _files.File(explorer + @"\thumbcache_x.db\y.db");
        var run = Clean(CleanupCategoryId.Thumbnails);
        Assert.Equal((10, 2), (run.FreedBytes, run.DeletedFiles));
        Assert.True(_files.Exists(explorer + @"\autre.db"));
        Assert.True(_files.Exists(explorer + @"\thumbcache_x.db\y.db"));
    }

    [Fact]
    public void Les_noms_multiples_ne_sont_comptes_que_si_l_espace_est_vraiment_libere()
    {
        _files.File(OldWindows + @"\Windows\a.dll", 100);
        _files.HardLink(OldWindows + @"\WinSxS\a.dll", OldWindows + @"\Windows\a.dll");
        _files.File(@"C:\Données\partagé.bin", 1000);
        _files.HardLink(OldWindows + @"\partagé.bin", @"C:\Données\partagé.bin");
        Assert.Equal(100, Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).Bytes);
        var run = Clean(CleanupCategoryId.WindowsOld);
        Assert.Equal((100, 3), (run.FreedBytes, run.DeletedFiles));
        Assert.True(_files.Exists(@"C:\Données\partagé.bin"));
    }

    [Fact]
    public void L_annulation_agit_entre_deux_elements_et_rapporte_ce_qui_est_fait()
    {
        for (var i = 0; i < 5; i++)
        {
            _files.File($@"{Temp}\{i}.tmp", 10);
        }

        using var cancel = new CancellationTokenSource();
        _files.AfterDelete = _ => cancel.Cancel();
        var run = Engine.Clean(CleanupCategoryId.UserTemp, null, null, cancel.Token);
        Assert.True(run.IsCancelled);
        Assert.Null(run.IsVerified);
        Assert.Equal((10, 1), (run.FreedBytes, run.DeletedFiles));
        Assert.Throws<OperationCanceledException>(() => Engine.Measure(CleanupCategoryId.UserTemp, null, null, cancel.Token));
    }

    [Fact]
    public void Un_dossier_deporte_par_un_lien_parent_est_signale_et_ignore()
    {
        _files.File(Temp + @"\a.tmp");
        _resolver.Links[@"C:\Users\Zoé\AppData\Local"] = @"D:\Ailleurs";
        Assert.Equal(1, Engine.Measure(CleanupCategoryId.UserTemp, null, null, default).Skipped[SkipReason.Relocated]);
        Assert.Equal(0, Clean(CleanupCategoryId.UserTemp).DeletedFiles);
        Assert.Empty(_files.Opened);
    }

    [Fact]
    public void Une_cible_etrangere_a_la_categorie_est_refusee()
    {
        _files.File(@"C:\Users\Zoé\Documents\thèse.docx");
        var run = Engine.Clean(
            CleanupCategoryId.BrowserCache,
            [new CleanupTarget(@"C:\Users\Zoé", ["Documents"], CleanupScope.ContentsOnly)],
            null,
            default);
        Assert.Equal(0, run.DeletedFiles);
        Assert.True(_files.Exists(@"C:\Users\Zoé\Documents\thèse.docx"));
    }

    [Fact]
    public void Une_arborescence_tres_profonde_ne_fait_pas_deborder_la_pile()
    {
        var path = Temp + string.Concat(Enumerable.Repeat(@"\d", 4000));
        _files.File(path + @"\x.tmp", 3);
        Assert.Equal(3, Clean(CleanupCategoryId.UserTemp).FreedBytes);
        Assert.False(_files.Exists(Temp + @"\d"));
    }

    [Theory]
    [InlineData(CleanupCategoryId.RecycleBin)]
    [InlineData(CleanupCategoryId.ComponentStore)]
    public void Une_categorie_sans_chemin_ne_fait_rien_dans_le_moteur(CleanupCategoryId category)
    {
        Assert.Equal(0, Clean(category).DeletedFiles);
        Assert.Empty(_files.Listed);
    }

    private CleanupRun Clean(CleanupCategoryId category) => Engine.Clean(category, null, null, default);
}
