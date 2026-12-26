using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Cleaning;

public class CleanupServiceTests
{
    private const string Local = @"C:\Users\Zoé\AppData\Local";
    private const string Chrome = Local + @"\Google\Chrome\User Data\Default\Cache\f_1";
    private const string Edge = Local + @"\Microsoft\Edge\User Data\Default\Cache\f_1";

    private readonly FakeCleanupFileSystem _files = new();
    private readonly FakePrograms _programs = new();
    private readonly FakeRecycleBin _bin = new();
    private readonly FakeUpdates _updates = new();
    private readonly FakeStorage _storage = new();
    private readonly FakeElevatedClient _elevated = new();
    private readonly FakeHistory _history = new();
    private readonly CleanupService _service;

    public CleanupServiceTests()
    {
        var locations = new FakeLocations();
        var time = new FixedTime(FakeCleanupFileSystem.Now);
        _service = new(new()
        {
            Engine = new(_files, new PathGuard(locations, new FakeResolver()), locations, time, () => TimeSpan.FromHours(5)),
            Files = _files,
            Locations = locations,
            Programs = _programs,
            RecycleBin = _bin,
            Updates = _updates,
            Storage = _storage,
            Elevated = _elevated,
            History = _history,
            Time = time,
        });
    }

    [Fact]
    public async Task L_analyse_decrit_les_huit_categories_sans_rien_supprimer_ni_demander_de_droits()
    {
        _files.File(Local + @"\Temp\a.tmp", 10);
        _files.File(Chrome, 20);
        _files.Folder(@"C:\Windows\Temp").IsDenied = true;
        _files.Folder(@"C:\Windows.old");
        _bin.Content[@"C:\"] = (30, 3);
        var all = (await _service.AnalyzeAsync(null, default)).ToDictionary(a => a.Category.Id);
        Assert.Equal(8, all.Count);
        Assert.Equal(10, all[CleanupCategoryId.UserTemp].EstimatedBytes);
        Assert.Equal(20, all[CleanupCategoryId.BrowserCache].EstimatedBytes);
        Assert.Equal(CategoryAvailability.Empty, all[CleanupCategoryId.Thumbnails].Availability);
        Assert.Equal((30L, 3), (all[CleanupCategoryId.RecycleBin].EstimatedBytes, all[CleanupCategoryId.RecycleBin].ItemCount));
        foreach (var id in new[] { CleanupCategoryId.WindowsTemp, CleanupCategoryId.WindowsOld, CleanupCategoryId.ComponentStore })
        {
            Assert.Equal(CategoryAvailability.SizeUnknown, all[id].Availability);
            Assert.Null(all[id].EstimatedBytes);
        }

        Assert.Empty(_elevated.Batches);
        Assert.True(_files.Exists(Chrome));
    }

    [Fact]
    public async Task Un_navigateur_ouvert_est_nomme_et_les_autres_sont_nettoyes()
    {
        _files.File(Chrome, 20);
        _files.File(Edge, 5);
        _programs.Running.Add("chrome");
        var analysis = await Analyze(CleanupCategoryId.BrowserCache);
        Assert.Equal((CategoryAvailability.Available, 5L), (analysis.Availability, analysis.EstimatedBytes));
        Assert.Contains("Google Chrome est ouvert", analysis.Note, StringComparison.Ordinal);

        var report = await Execute(false, analysis);
        Assert.Equal((ActionOutcome.Partial, 5L), (report.Outcome, report.FreedBytes));
        Assert.Contains("Google Chrome", report.Text(), StringComparison.Ordinal);
        Assert.True(_files.Exists(Chrome));
        Assert.False(_files.Exists(Edge));
    }

    [Fact]
    public async Task Tous_les_navigateurs_ouverts_bloquent_la_categorie()
    {
        _files.File(Chrome, 20);
        _programs.Running.Add("chrome");
        var analysis = await Analyze(CleanupCategoryId.BrowserCache);
        Assert.Equal(CategoryAvailability.Blocked, analysis.Availability);
        Assert.False((await _service.SimulateAsync([analysis], false, default)).Recap.CanConfirm);
    }

    [Fact]
    public async Task Un_navigateur_rouvert_apres_l_analyse_est_epargne()
    {
        _files.File(Chrome, 20);
        var analysis = await Analyze(CleanupCategoryId.BrowserCache);
        _programs.Running.Add("chrome");
        await Execute(false, analysis);
        Assert.True(_files.Exists(Chrome));
    }

    [Theory]
    [InlineData(HealthState.Unhealthy, false, 0)]
    [InlineData(HealthState.Warning, true, 1)]
    [InlineData(HealthState.Unknown, true, 1)]
    [InlineData(HealthState.Healthy, true, 0)]
    public async Task La_sante_du_disque_bloque_ou_avertit(HealthState health, bool canConfirm, int warnings)
    {
        _storage.SystemHealth = health;
        _files.File(Local + @"\Temp\a.tmp");
        var recap = (await _service.SimulateAsync([await Analyze(CleanupCategoryId.UserTemp)], false, default)).Recap;
        Assert.Equal(canConfirm, recap.CanConfirm);
        Assert.Equal(warnings, recap.Warnings.Count);
    }

    [Fact]
    public async Task Une_sante_illisible_est_annoncee_inconnue()
    {
        _storage.Fails = true;
        _files.File(Local + @"\Temp\a.tmp");
        var recap = (await _service.SimulateAsync([await Analyze(CleanupCategoryId.UserTemp)], false, default)).Recap;
        Assert.True(recap.CanConfirm);
        Assert.Contains("inconnu", Assert.Single(recap.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task La_corbeille_d_un_disque_en_panne_bloque()
    {
        _storage.DataHealth = HealthState.Unhealthy;
        _bin.Content[@"D:\"] = (30, 3);
        var recap = (await _service.SimulateAsync([await Analyze(CleanupCategoryId.RecycleBin)], false, default)).Recap;
        Assert.Contains("D:", Assert.Single(recap.Blockers), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Le_recapitulatif_annonce_le_pire_des_choix_et_les_tailles_inconnues()
    {
        _files.File(Chrome, 20);
        _files.File(Local + @"\Temp\a.tmp", 10);
        var recap = (await _service.SimulateAsync(
            [await Analyze(CleanupCategoryId.BrowserCache), await Analyze(CleanupCategoryId.UserTemp), await Analyze(CleanupCategoryId.ComponentStore)],
            true,
            default)).Recap;
        Assert.Equal(Reversibility.Irreversible, recap.Reversibility);
        Assert.Equal(RiskLevel.Medium, recap.Risk);
        Assert.True(recap.RequiresElevation && recap.SuggestRestorePoint);
        Assert.Equal(30, recap.EstimatedGainBytes);
        Assert.Contains(recap.Lines, l => l.Value == "inconnu");
        Assert.Contains(recap.Lines, l => l.Value.Contains("pas vos fichiers personnels", StringComparison.Ordinal));
        Assert.Contains(recap.Warnings, w => w.Contains("inconnue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Une_description_falsifiee_par_l_appelant_est_remplacee_par_le_catalogue()
    {
        var fake = CleanupCatalog.Get(CleanupCategoryId.UserTemp) with { Reversibility = Reversibility.Reversible, Risk = RiskLevel.None };
        var recap = (await _service.SimulateAsync(
            [new() { Category = fake, Availability = CategoryAvailability.Available, EstimatedBytes = 1 }], false, default)).Recap;
        Assert.Equal(Reversibility.Irreversible, recap.Reversibility);
    }

    [Fact]
    public async Task Rien_a_nettoyer_est_bloque() =>
        Assert.False((await _service.SimulateAsync([await Analyze(CleanupCategoryId.UserTemp)], false, default)).Recap.CanConfirm);

    [Fact]
    public async Task Windows_old_exige_la_mesure_administrateur_puis_annonce_les_fichiers_personnels()
    {
        _files.Folder(@"C:\Windows.old");
        var analysis = await Analyze(CleanupCategoryId.WindowsOld);
        Assert.False((await _service.SimulateAsync([analysis], false, default)).Recap.CanConfirm);

        _elevated.Answer = _ => new()
        {
            Status = ElevatedStatus.Succeeded,
            CategoryMeasurements = new Dictionary<CleanupCategoryId, CategoryMeasurement>
            {
                [CleanupCategoryId.WindowsOld] = new() { Bytes = 900, Files = 9, PersonalFileCount = 4, PersonalFileBytes = 70, Note = "note" },
            },
        };
        analysis = Assert.Single(await _service.AnalyzeElevatedAsync([analysis], null, default));
        var simulation = await _service.SimulateAsync([analysis], false, default);
        Assert.True(simulation.Recap.CanConfirm);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("4 anciens fichiers personnels", StringComparison.Ordinal));

        _elevated.Answer = _ => new() { Status = ElevatedStatus.Succeeded, FreedBytes = 900, IsVerified = true };
        await _service.ExecuteAsync(simulation.Confirm(), null, default);
        var request = Assert.IsType<CleanSystemCategoryRequest>(Assert.Single(_elevated.Batches[^1]));
        Assert.Equal(4, request.AcknowledgedPersonalFiles);
    }

    [Fact]
    public async Task Windows_old_sans_document_trouve_avertit_quand_meme_des_donnees_de_programmes()
    {
        var recap = (await _service.SimulateAsync(
            [new()
            {
                Category = CleanupCatalog.Get(CleanupCategoryId.WindowsOld), Availability = CategoryAvailability.Available,
                EstimatedBytes = 1, PersonalFileCount = 0, PersonalFileBytes = 0,
            }],
            false,
            default)).Recap;
        Assert.Contains(recap.Warnings, w => w.Contains("courriers, mots de passe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Une_mesure_administrateur_refusee_garde_l_analyse()
    {
        _elevated.Answer = _ => new() { Status = ElevatedStatus.Declined };
        var analysis = Assert.Single(await _service.AnalyzeElevatedAsync([await Analyze(CleanupCategoryId.ComponentStore)], null, default));
        Assert.Equal(CategoryAvailability.SizeUnknown, analysis.Availability);
        Assert.Contains("refusé", analysis.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Point_de_restauration_en_echec_rien_de_systeme_n_est_nettoye()
    {
        _files.File(Local + @"\Temp\a.tmp", 10);
        _elevated.Answer = request => request is CreateRestorePointRequest
            ? new() { Status = ElevatedStatus.Failed, Message = "La protection du système est désactivée." }
            : new() { Status = ElevatedStatus.Failed, Message = "Non exécuté : le point de restauration demandé n'a pas pu être créé." };
        var report = await Execute(true, await Analyze(CleanupCategoryId.UserTemp), await Analyze(CleanupCategoryId.ComponentStore));
        Assert.IsType<CreateRestorePointRequest>(_elevated.Batches.Single()[0]);
        Assert.Equal((ActionOutcome.Partial, 10L), (report.Outcome, report.FreedBytes));
        Assert.Contains("Non exécuté", report.Text(), StringComparison.Ordinal);
        Assert.Contains("protection du système est désactivée", report.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refus_administrateur_la_partie_utilisateur_est_faite_et_c_est_explique()
    {
        _files.File(Local + @"\Temp\a.tmp", 10);
        _elevated.Answer = _ => new() { Status = ElevatedStatus.Declined };
        var report = await Execute(false, await Analyze(CleanupCategoryId.UserTemp), await Analyze(CleanupCategoryId.ComponentStore));
        Assert.Equal((ActionOutcome.Partial, 10L), (report.Outcome, report.FreedBytes));
        Assert.Contains("accord administrateur a été refusé", report.Summary, StringComparison.Ordinal);

        report = await Execute(false, await Analyze(CleanupCategoryId.ComponentStore));
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Null(report.FreedBytes);
    }

    [Fact]
    public async Task Un_seul_lot_administrateur_et_un_historique_avant_apres()
    {
        _files.File(@"C:\Windows\Temp\a.tmp", 5);
        _files.File(@"C:\Windows\SoftwareDistribution\Download\a.cab", 6);
        CategoryAnalysis[] selected = [await Analyze(CleanupCategoryId.WindowsTemp), await Analyze(CleanupCategoryId.WindowsUpdateCache)];
        _storage.FreeBytes.Enqueue(1000); // simulation
        _storage.FreeBytes.Enqueue(1000);
        _storage.FreeBytes.Enqueue(1011);
        _elevated.Answer = r => new()
        {
            Status = ElevatedStatus.Succeeded, FreedBytes = ((CleanSystemCategoryRequest)r).Category == CleanupCategoryId.WindowsTemp ? 5 : 6, IsVerified = true,
        };
        var report = await Execute(false, selected);
        Assert.Equal(2, Assert.Single(_elevated.Batches).Count);
        Assert.Equal((ActionOutcome.Succeeded, 11L), (report.Outcome, report.FreedBytes));
        Assert.Equal(VerificationState.Verified, report.Verification.State);
        var entry = Assert.Single(_history.Entries);
        Assert.Equal((HistoryKind.Cleanup, 1000L, 1011L), (entry.Kind, entry.FreeBefore![@"C:\"], entry.FreeAfter![@"C:\"]));
        Assert.Null(entry.Undo);
        Assert.Equal(report.Id, entry.Id);
    }

    [Fact]
    public async Task Le_cache_Windows_Update_est_bloque_pendant_une_installation()
    {
        _files.File(@"C:\Windows\SoftwareDistribution\Download\a.cab");
        _updates.Activity = UpdateActivity.Installing;
        Assert.Equal(CategoryAvailability.Blocked, (await Analyze(CleanupCategoryId.WindowsUpdateCache)).Availability);
    }

    [Fact]
    public async Task La_corbeille_est_videe_et_verifiee()
    {
        _bin.Content[@"C:\"] = (30, 3);
        _bin.Content[@"D:\"] = (12, 1);
        var report = await Execute(false, await Analyze(CleanupCategoryId.RecycleBin));
        Assert.Equal((ActionOutcome.Succeeded, 42L, 4), (report.Outcome, report.FreedBytes, report.ProcessedCount));
    }

    [Theory]
    [InlineData(@"E:\")]
    [InlineData(@"F:\")]
    [InlineData(@"G:\")]
    public async Task La_corbeille_d_un_disque_externe_ou_inconnu_est_exclue_et_signalee(string root)
    {
        _bin.Content[root] = (3000, 3);
        var analysis = await Analyze(CleanupCategoryId.RecycleBin);
        Assert.Equal(CategoryAvailability.Blocked, analysis.Availability);
        Assert.Contains(root[..2], analysis.Note, StringComparison.Ordinal);

        _bin.Content[@"C:\"] = (30, 3);
        analysis = await Analyze(CleanupCategoryId.RecycleBin);
        Assert.Equal((CategoryAvailability.Available, 30L), (analysis.Availability, analysis.EstimatedBytes));
        await Execute(false, analysis);
        Assert.Equal([@"C:\"], _bin.Emptied);
    }

    [Fact]
    public async Task Sans_information_sur_les_disques_aucune_corbeille_n_est_proposee()
    {
        _storage.Fails = true;
        _bin.Content[@"C:\"] = (30, 3);
        Assert.Equal(CategoryAvailability.Blocked, (await Analyze(CleanupCategoryId.RecycleBin)).Availability);
    }

    [Fact]
    public async Task Le_recapitulatif_nomme_chaque_corbeille()
    {
        _bin.Content[@"C:\"] = (30, 3);
        _bin.Content[@"D:\"] = (12, 1);
        var recap = (await _service.SimulateAsync([await Analyze(CleanupCategoryId.RecycleBin)], false, default)).Recap;
        Assert.Equal(["Corbeille du disque C:", "Corbeille du disque D:"], recap.Lines.Select(l => l.Label));
        Assert.Equal("12\u00A0o, 1 élément", recap.Lines[1].Value);
    }

    [Fact]
    public async Task Une_corbeille_echangee_entre_deux_disques_n_est_pas_videe()
    {
        _bin.Content[@"C:\"] = (5000, 10);
        _bin.Content[@"D:\"] = (0, 0);
        var analysis = await Analyze(CleanupCategoryId.RecycleBin);
        _bin.Content[@"C:\"] = (1000, 2);
        _bin.Content[@"D:\"] = (3000, 3);
        Assert.Equal(ActionOutcome.Failed, (await Execute(false, analysis)).Outcome);
        Assert.Empty(_bin.Emptied);
    }

    [Fact]
    public async Task Une_seule_corbeille_modifiee_n_empeche_pas_de_vider_l_autre()
    {
        _bin.Content[@"C:\"] = (30, 3);
        _bin.Content[@"D:\"] = (12, 1);
        var analysis = await Analyze(CleanupCategoryId.RecycleBin);
        _bin.Content[@"D:\"] = (11, 1);
        var report = await Execute(false, analysis);
        Assert.Equal((ActionOutcome.Partial, 30L), (report.Outcome, report.FreedBytes));
        Assert.Equal([@"C:\"], _bin.Emptied);
    }

    [Fact]
    public async Task Le_resultat_de_l_outil_de_Windows_n_est_pas_dit_remesure()
    {
        _elevated.Answer = _ => new() { Status = ElevatedStatus.Succeeded, ProcessedCount = 1 };
        var report = await Execute(false, await Analyze(CleanupCategoryId.ComponentStore));
        Assert.Equal((ActionOutcome.Succeeded, VerificationState.NotVerifiable), (report.Outcome, report.Verification.State));
        Assert.Contains("n'a pas été remesuré", report.Verification.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Nouvelle mesure faite", report.Verification.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_annulation_partielle_n_est_jamais_annoncee_verifiee()
    {
        _files.File(@"C:\Windows\Temp\a.tmp", 5);
        _files.File(Local + @"\Temp\a.tmp", 10);
        _files.File(Local + @"\Temp\b.tmp", 10);
        var simulation = await _service.SimulateAsync(
            [await Analyze(CleanupCategoryId.WindowsTemp), await Analyze(CleanupCategoryId.UserTemp)], false, default);
        using var cancel = new CancellationTokenSource();
        _files.AfterDelete = _ => cancel.Cancel();
        var report = await _service.ExecuteAsync(simulation.Confirm(), null, cancel.Token);
        Assert.Equal((ActionOutcome.Cancelled, VerificationState.NotVerifiable), (report.Outcome, report.Verification.State));
    }

    [Fact]
    public async Task Une_corbeille_remplie_apres_l_analyse_n_est_pas_videe()
    {
        _bin.Content[@"C:\"] = (30, 3);
        var analysis = await Analyze(CleanupCategoryId.RecycleBin);
        _bin.Content[@"C:\"] = (31, 4);
        var report = await Execute(false, analysis);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Equal((31, 4), _bin.Content[@"C:\"]);
        Assert.Contains("a changé", report.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_corbeille_refusee_ne_fait_pas_croire_a_un_gain()
    {
        _bin.Content[@"C:\"] = (30, 3);
        _bin.Content[@"D:\"] = (12, 1);
        _bin.Refused.Add(@"D:\");
        var report = await Execute(false, await Analyze(CleanupCategoryId.RecycleBin));
        Assert.Equal((ActionOutcome.Partial, 30L), (report.Outcome, report.FreedBytes));
        Assert.Equal(VerificationState.Mismatch, report.Verification.State);
    }

    [Fact]
    public async Task L_annulation_rend_un_compte_rendu_et_une_trace()
    {
        _files.File(Local + @"\Temp\a.tmp", 10);
        _files.File(Local + @"\Temp\b.tmp", 10);
        _files.File(Local + @"\Microsoft\Windows\Explorer\thumbcache_1.db", 10);
        var simulation = await _service.SimulateAsync(
            [await Analyze(CleanupCategoryId.UserTemp), await Analyze(CleanupCategoryId.Thumbnails)], false, default);
        using var cancel = new CancellationTokenSource();
        _files.AfterDelete = _ => cancel.Cancel();
        var report = await _service.ExecuteAsync(simulation.Confirm(), null, cancel.Token);
        Assert.Equal((ActionOutcome.Cancelled, 10L), (report.Outcome, report.FreedBytes));
        Assert.True(_files.Exists(Local + @"\Microsoft\Windows\Explorer\thumbcache_1.db"));
        Assert.Single(_history.Entries);
    }

    private async Task<CategoryAnalysis> Analyze(CleanupCategoryId id) =>
        (await _service.AnalyzeAsync(null, default)).Single(a => a.Category.Id == id);

    private async Task<ExecutionReport> Execute(bool restorePoint, params CategoryAnalysis[] selected) =>
        await _service.ExecuteAsync((await _service.SimulateAsync(selected, restorePoint, default)).Confirm(), null, default);
}
