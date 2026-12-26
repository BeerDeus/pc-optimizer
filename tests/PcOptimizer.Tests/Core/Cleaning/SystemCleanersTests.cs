using System.IO;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Cleaning;

public class SystemCleanersTests
{
    private const string Download = @"C:\Windows\SoftwareDistribution\Download";
    private const string OldUsers = @"C:\Windows.old\Users";

    private readonly FakeCleanupFileSystem _files = new();
    private readonly FakeUpdates _updates = new();
    private readonly FakeServiceController _services = new();
    private readonly FakePrivileges _privileges = new();
    private readonly FakeCommands _commands = new();
    private readonly FakeLocations _locations = new();
    private readonly CleanupEngine _engine;

    public SystemCleanersTests() =>
        _engine = new(_files, new PathGuard(_locations, new FakeResolver()), _locations, new FixedTime(FakeCleanupFileSystem.Now), () => TimeSpan.FromHours(5));

    private WindowsUpdateCleaner Update => new(_engine, _updates, _services);

    private WindowsOldCleaner WindowsOld => new(_engine, _files, _locations, _privileges);

    private ComponentStoreCleaner Components => new(_commands, _updates);

    [Theory]
    [InlineData(UpdateActivity.Installing)]
    [InlineData(UpdateActivity.RebootPending)]
    [InlineData(UpdateActivity.Unknown)]
    public async Task Rien_n_est_touche_pendant_une_mise_a_jour(UpdateActivity activity)
    {
        _updates.Activity = activity;
        _files.File(Download + @"\a.cab");
        _services.States["wuauserv"] = ServiceRunState.Running;
        Assert.Equal(ElevatedStatus.Failed, Update.Clean(null, default).Status);
        Assert.Equal(ElevatedStatus.Failed, (await Components.CleanAsync(null, default)).Status);
        Assert.True(Update.Measure(null, default).IsBlocked);
        Assert.Empty(_services.Calls);
        Assert.Empty(_commands.Commands);
        Assert.True(_files.Exists(Download + @"\a.cab"));
    }

    [Fact]
    public void Seuls_les_services_en_marche_sont_arretes_puis_relances()
    {
        _files.File(Download + @"\a.cab", 12);
        _services.States["wuauserv"] = ServiceRunState.Running;
        _services.States["bits"] = ServiceRunState.Stopped;
        var response = Update.Clean(null, default);
        Assert.Equal((ElevatedStatus.Succeeded, 12L), (response.Status, response.FreedBytes));
        Assert.Equal(["stop wuauserv", "start wuauserv"], _services.Calls);
        Assert.Equal(ServiceRunState.Stopped, _services.States["bits"]);
    }

    [Fact]
    public void Les_services_sont_relances_meme_si_un_arret_echoue_ou_si_on_annule()
    {
        _files.File(Download + @"\a.cab");
        _services.States["wuauserv"] = _services.States["bits"] = ServiceRunState.Running;
        _services.RefuseStop.Add("bits");
        Assert.Equal(ElevatedStatus.Failed, Update.Clean(null, default).Status);
        Assert.Equal(["stop wuauserv", "stop bits", "start bits", "start wuauserv"], _services.Calls);
        Assert.True(_files.Exists(Download + @"\a.cab"));

        _services.Calls.Clear();
        using var cancel = new CancellationTokenSource();
        _services.OnStop = cancel.Cancel;
        Assert.Equal(ElevatedStatus.Cancelled, Update.Clean(null, cancel.Token).Status);
        Assert.Equal(["stop wuauserv", "start wuauserv"], _services.Calls);
        Assert.True(_files.Exists(Download + @"\a.cab"));
    }

    [Fact]
    public void Un_service_non_relance_est_signale()
    {
        _services.States["wuauserv"] = ServiceRunState.Running;
        _services.RefuseStart.Add("wuauserv");
        _files.File(Download + @"\a.cab");
        var response = Update.Clean(null, default);
        Assert.Equal(ElevatedStatus.Partial, response.Status);
        Assert.Contains("Redémarrez", Assert.Single(response.Issues).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_service_en_transition_empeche_le_nettoyage()
    {
        _services.States["wuauserv"] = ServiceRunState.Changing;
        Assert.Equal(ElevatedStatus.Failed, Update.Clean(null, default).Status);
        Assert.Empty(_services.Calls);
    }

    [Fact]
    public void L_analyse_de_Windows_old_compte_les_seuls_fichiers_personnels()
    {
        _files.File(OldUsers + @"\Paul\Documents\thèse.docx", 500);
        _files.File(OldUsers + @"\Paul\Desktop\photo.jpg", 300);
        _files.File(OldUsers + @"\Paul\Desktop\desktop.ini");
        _files.File(OldUsers + @"\Paul\Desktop\Jeu.lnk");
        _files.File(OldUsers + @"\Paul\NTUSER.DAT");
        _files.File(OldUsers + @"\Paul\AppData\Local\x.db");
        _files.File(OldUsers + @"\Default\Documents\modèle.txt");
        _files.Link(OldUsers + @"\All Users");
        var measure = WindowsOld.Measure(null, default);
        Assert.Equal((2, 800L), (measure.PersonalFileCount, measure.PersonalFileBytes));
        Assert.Contains("2 anciens fichiers personnels", measure.Note, StringComparison.Ordinal);
        Assert.Contains("ne sont pas toutes comptées", measure.Note, StringComparison.Ordinal);
        Assert.Equal(0, _privileges.Active);
        Assert.Equal(["lecture"], _privileges.Uses);
    }

    [Theory]
    [InlineData(@"AppData\Local\Microsoft\Outlook\archive.pst", true)]
    [InlineData(@"AppData\Local\Microsoft\Outlook\compte.ost", true)]
    [InlineData(@"AppData\Roaming\Thunderbird\Profiles\ab.default\Mail\Local Folders\Inbox", true)]
    [InlineData(@"AppData\Roaming\Mozilla\Firefox\Profiles\ab.default\logins.json", true)]
    [InlineData(@"AppData\Roaming\Mozilla\Firefox\Profiles\ab.default\cache2\x", false)]
    [InlineData(@"AppData\Roaming\Microsoft\Sticky Notes\StickyNotes.snt", true)]
    [InlineData(@"AppData\Local\Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState\plum.sqlite", true)]
    [InlineData(@"AppData\Local\Programme\x.db", false)]
    [InlineData(@"Local Settings\Application Data\Microsoft\Outlook\Outlook.pst", true)]
    public void Les_courriers_et_notes_des_anciens_programmes_sont_comptes(string relative, bool isCounted)
    {
        var path = OldUsers + @"\Paul\" + relative;
        _files.File(path, 4_000);
        Assert.Equal(isCounted ? 1 : 0, WindowsOld.Measure(null, default).PersonalFileCount);
        Assert.Equal(isCounted ? ElevatedStatus.Failed : ElevatedStatus.Succeeded, WindowsOld.Clean(0, null, default).Status);
        Assert.Equal(isCounted, _files.Exists(path));
    }

    [Fact]
    public void Un_element_de_nature_inconnue_dans_les_anciens_profils_interdit_la_suppression()
    {
        _files.Folder(OldUsers + @"\Paul\OneDrive").IsUnidentified = true;
        Assert.Null(WindowsOld.Measure(null, default).PersonalFileCount);
        Assert.Equal(ElevatedStatus.Failed, WindowsOld.Clean(1000, null, default).Status);
        Assert.DoesNotContain(_files.Opened, p => p.Contains("OneDrive", StringComparison.Ordinal));
    }

    [Fact]
    public void Windows_Update_n_est_plus_interroge_une_fois_son_service_arrete()
    {
        _files.File(Download + @"\a.cab");
        _services.States["wuauserv"] = ServiceRunState.Running;
        _updates.OnRead = () => Assert.NotEqual(ServiceRunState.Stopped, _services.States["wuauserv"]);
        Assert.Equal(ElevatedStatus.Succeeded, Update.Clean(null, default).Status);

        _files.File(Download + @"\b.cab");
        _updates.ActivityWithoutService = UpdateActivity.Installing;
        Assert.Equal(ElevatedStatus.Failed, Update.Clean(null, default).Status);
        Assert.True(_files.Exists(Download + @"\b.cab"));
        Assert.Equal(ServiceRunState.Running, _services.States["wuauserv"]);
    }

    [Theory]
    [InlineData(false, false, false, false, UpdateActivity.None)]
    [InlineData(true, null, null, null, UpdateActivity.Installing)]
    [InlineData(null, true, false, true, UpdateActivity.Installing)]
    [InlineData(null, false, true, false, UpdateActivity.RebootPending)]
    [InlineData(false, false, false, true, UpdateActivity.RebootPending)]
    [InlineData(null, false, false, false, UpdateActivity.Unknown)]
    [InlineData(false, null, false, false, UpdateActivity.Unknown)]
    [InlineData(false, false, null, false, UpdateActivity.Unknown)]
    [InlineData(false, false, false, null, UpdateActivity.Unknown)]
    public void Un_indice_illisible_vaut_etat_inconnu(bool? busy, bool? running, bool? reboot, bool? recorded, UpdateActivity expected) =>
        Assert.Equal(expected, new UpdateSignals(busy, running, reboot, recorded).Evaluate());

    [Fact]
    public void Le_dossier_de_travail_est_supprime_en_entier_sans_suivre_ses_liens()
    {
        const string scratch = @"C:\Windows\Temp\PCOptimizer-abc";
        _files.File(scratch + @"\DISM\fr\a.dll", date: FakeCleanupFileSystem.Now);
        _files.Link(scratch + @"\lien");
        var cleaner = new ScratchFolderCleaner(_files, new PathGuard(_locations, new FakeResolver()));
        Assert.True(cleaner.TryDelete(scratch));
        Assert.False(_files.Exists(scratch));
        Assert.True(cleaner.TryDelete(scratch), "Déjà supprimé : rien à redire.");

        _files.File(@"C:\Windows\System32\a.dll");
        Assert.False(cleaner.TryDelete(@"C:\Windows\System32"));
        Assert.True(_files.Exists(@"C:\Windows\System32\a.dll"));

        _files.File(scratch + @"\ouvert.dll").IsLocked = true;
        Assert.False(cleaner.TryDelete(scratch));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    public void Windows_old_refuse_si_des_fichiers_personnels_n_ont_pas_ete_annonces(int? acknowledged)
    {
        _files.File(OldUsers + @"\Paul\Documents\a.docx");
        _files.File(OldUsers + @"\Paul\Documents\b.docx");
        var response = WindowsOld.Clean(acknowledged, null, default);
        Assert.Equal(ElevatedStatus.Failed, response.Status);
        Assert.Contains("Non annoncé", response.Message, StringComparison.Ordinal);
        Assert.True(_files.Exists(OldUsers + @"\Paul\Documents\a.docx"));
        Assert.Empty(_files.Opened);
    }

    [Fact]
    public void Windows_old_annonce_est_supprime_en_entier()
    {
        _files.File(OldUsers + @"\Paul\Documents\a.docx", 10);
        _files.File(@"C:\Windows.old\Windows\System32\b.dll", 20);
        var response = WindowsOld.Clean(1, null, default);
        Assert.Equal((ElevatedStatus.Succeeded, 30L, true), (response.Status, response.FreedBytes, response.IsVerified));
        Assert.False(_files.Exists(@"C:\Windows.old"));
        Assert.Equal(0, _privileges.Active);
    }

    [Fact]
    public void Windows_old_illisible_est_refuse()
    {
        _files.Folder(OldUsers + @"\Paul").IsDenied = true;
        Assert.Null(WindowsOld.Measure(null, default).PersonalFileCount);
        Assert.Equal(ElevatedStatus.Failed, WindowsOld.Clean(100, null, default).Status);
    }

    [Fact]
    public async Task Dism_reussi_ou_en_attente_de_redemarrage()
    {
        _commands.Output = ["", "[=====       20.0%       ]", "[==========100.0%==========]"];
        var steps = new List<double?>();
        var response = await Components.CleanAsync(steps.Add, default);
        Assert.Equal(ElevatedStatus.Succeeded, response.Status);
        Assert.Null(response.FreedBytes);
        Assert.Null(response.IsVerified);
        Assert.Equal([0.2, 1], steps);
        _commands.ExitCode = 3010;
        Assert.Contains("Redémarrez", (await Components.CleanAsync(null, default)).Message, StringComparison.Ordinal);
        _commands.ExitCode = unchecked((int)0x800F0806);
        response = await Components.CleanAsync(null, default);
        Assert.Equal(ElevatedStatus.Failed, response.Status);
        Assert.Contains("0x800F0806", response.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dism_annule_ou_absent_est_explique()
    {
        _commands.Error = new OperationCanceledException();
        var response = await Components.CleanAsync(null, default);
        Assert.Equal(ElevatedStatus.Cancelled, response.Status);
        Assert.Contains("arrière-plan", response.Message, StringComparison.Ordinal);
        _commands.Error = new IOException("introuvable");
        Assert.Equal(ElevatedStatus.Failed, (await Components.CleanAsync(null, default)).Status);
        Assert.Null((await Components.MeasureAsync(default)).Bytes);
    }

    [Theory]
    [InlineData("    Backups and Disabled Features : 1.50 GB", "    Cache and Temporary Data : 512.00 MB", "Component Store Cleanup Recommended : Yes")]
    [InlineData("    Sauvegardes et fonctionnalités désactivées : 1,50 Go", "    Cache et données temporaires : 512,00 Mo", "Nettoyage du magasin de composants recommandé : Oui")]
    [InlineData("    Sauvegardes et fonctionnalit\uFFFDs d\uFFFDsactiv\uFFFDes : 1,50 GB", "    Cache et donn\uFFFDes temporaires : 512,00 MB", "Nettoyage du magasin de composants recommand\uFFFD : Oui")]
    public void Analyse_dism_en_francais_et_en_anglais(params string[] lines)
    {
        var analysis = DismOutput.Analyze(["Component Store (WinSxS) information:", "", .. lines]);
        Assert.Equal(2L * 1024 * 1024 * 1024, analysis.ReclaimableBytes);
        Assert.True(analysis.IsCleanupRecommended);
    }

    [Theory]
    [InlineData("Copias de seguridad y características deshabilitadas : 1,50 GB")]
    [InlineData("Backups and Disabled Features : 1 234,5 GB", "Cache and Temporary Data : 1 KB")]
    [InlineData("Backups and Disabled Features : beaucoup", "Cache and Temporary Data : 1 KB")]
    [InlineData("Backups and Disabled Features : 1.5 GB")]
    [InlineData]
    public void Analyse_dism_inattendue_donne_inconnu(params string[] lines) =>
        Assert.Null(DismOutput.Analyze(lines).ReclaimableBytes);

    [Fact]
    public async Task Dism_ne_recommande_rien_donne_zero()
    {
        _commands.Output = ["Component Store Cleanup Recommended : No"];
        var measure = await Components.MeasureAsync(default);
        Assert.Equal(0, measure.Bytes);
        Assert.Equal([SystemCommand.AnalyzeComponentStore], _commands.Commands);
    }

    [Theory]
    [InlineData("[   100,0 % ]", 1.0)]
    [InlineData("[ 3.8% ]", 0.038)]
    [InlineData("Version de l'outil : 10.0.26100", null)]
    [InlineData("999%", null)]
    public void Progression_dism(string line, double? expected) => Assert.Equal(expected, DismOutput.Progress(line));

    [Fact]
    public async Task L_analyse_administrateur_mesure_les_quatre_categories()
    {
        _files.File(@"C:\Windows\Temp\a.tmp", 5);
        _files.File(Download + @"\b.cab", 7);
        var handler = new SystemCleanupHandler(_engine, Update, WindowsOld, Components);
        _commands.ExitCode = 87;
        var response = await handler.HandleAsync(new AnalyzeSystemCleanupRequest(), null, default);
        Assert.Equal(ElevatedCategories.Allowed.Order(), response.CategorySizes!.Keys.Order());
        Assert.Equal(5, response.CategorySizes[CleanupCategoryId.WindowsTemp]);
        Assert.Equal(7, response.CategorySizes[CleanupCategoryId.WindowsUpdateCache]);
        Assert.Equal(0, response.CategorySizes[CleanupCategoryId.WindowsOld]);
        Assert.Null(response.CategorySizes[CleanupCategoryId.ComponentStore]);
        Assert.Equal(ElevatedStatus.Partial, response.Status);
        Assert.True(_files.Exists(@"C:\Windows\Temp\a.tmp"));
    }

    [Theory]
    [InlineData(CleanupCategoryId.UserTemp)]
    [InlineData(CleanupCategoryId.BrowserCache)]
    [InlineData(CleanupCategoryId.Thumbnails)]
    [InlineData(CleanupCategoryId.RecycleBin)]
    public void Le_gestionnaire_administrateur_refuse_les_dossiers_utilisateur(CleanupCategoryId category) =>
        Assert.False(new SystemCleanupHandler(_engine, Update, WindowsOld, Components).CanHandle(new CleanSystemCategoryRequest(category)));
}
