using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Startup;
using PcOptimizer.Tests.Core.History;

namespace PcOptimizer.Tests.Core.Startup;

public class StartupServiceTests
{
    private readonly FakeStartup _startup = new();
    private readonly FakeElevated _elevated;
    private readonly MemoryHistoryStore _history = new();
    private readonly ManualTime _time = new();
    private readonly StartupService _service;

    public StartupServiceTests()
    {
        _elevated = new(_startup);
        _service = new(_startup, _startup, _elevated, _history, _time);
    }

    private StartupEntry Add(string name = "Discord", bool enabled = true, StartupSource source = StartupSource.RegistryUser)
    {
        var entry = new StartupEntry { Id = $"{source}|{name}", Name = name, Command = $"{name}.exe", Source = source, IsEnabled = enabled };
        _startup.Entries.Add(entry);
        return entry;
    }

    private Task<ExecutionReport> Run(StartupEntry entry, bool enable) =>
        _service.ExecuteAsync(_service.Simulate(entry, enable).Confirm(), CancellationToken.None);

    // --- Simulation ---

    [Fact]
    public void La_simulation_ne_modifie_rien_et_annonce_que_c_est_reversible()
    {
        var recap = _service.Simulate(Add(), enable: false).Recap;
        Assert.True(recap.CanConfirm);
        Assert.Equal(Reversibility.Reversible, recap.Reversibility);
        Assert.Contains(recap.Lines, l => l is { Label: "Éditeur", Value: "inconnu" });
        Assert.False(recap.RequiresElevation);
        Assert.Empty(_startup.Writes);
        Assert.Empty(_history.Appended);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Un_etat_deja_identique_bloque(bool enabled) =>
        Assert.Contains("déjà", Assert.Single(_service.Simulate(Add(enabled: enabled), enabled).Recap.Blockers), StringComparison.Ordinal);

    [Fact]
    public void Une_entree_protegee_est_bloquee_meme_si_l_inventaire_ne_l_a_pas_signalee()
    {
        var simulation = _service.Simulate(Add("SecurityHealth", source: StartupSource.RegistryMachine), enable: false);
        Assert.Equal([StartupProtection.WindowsSecurityReason], simulation.Recap.Blockers);
        Assert.Throws<InvalidOperationException>(simulation.Confirm);
    }

    [Fact]
    public async Task La_liste_remplit_les_raisons_de_protection_sans_effacer_celles_de_l_inventaire()
    {
        Add();
        Add("SecurityHealth");
        _startup.Entries.Add(Add("Pilote") with { ProtectedReason = "raison d'origine" });
        var entries = await _service.ListAsync(CancellationToken.None);
        Assert.Equal([null, StartupProtection.WindowsSecurityReason, null, "raison d'origine"], entries.Select(e => e.ProtectedReason));
    }

    [Theory]
    [InlineData(StartupSource.RegistryUser, false, false)]
    [InlineData(StartupSource.FolderUser, false, false)]
    [InlineData(StartupSource.PackagedApp, false, false)]
    [InlineData(StartupSource.RegistryMachine, false, true)]
    [InlineData(StartupSource.RegistryMachine32, false, true)]
    [InlineData(StartupSource.FolderMachine, false, true)]
    [InlineData(StartupSource.RegistryMachine, true, false)]
    public void L_accord_administrateur_n_est_annonce_que_s_il_est_necessaire(StartupSource source, bool alreadyElevated, bool expected)
    {
        _elevated.IsElevated = alreadyElevated;
        Assert.Equal(expected, _service.Simulate(Add(source: source), false).Recap.RequiresElevation);
    }

    [Fact]
    public void Avertissements_selon_le_programme()
    {
        Assert.Contains("son", Assert.Single(_service.Simulate(Add("RtkAudUService"), false).Recap.Warnings), StringComparison.Ordinal);
        Assert.Empty(_service.Simulate(Add("RtkAudUService2", enabled: false), true).Recap.Warnings);
        Assert.Contains("n'existe plus", Assert.Single(_service.Simulate(Add("Vieux", false) with { TargetMissing = true }, true).Recap.Warnings), StringComparison.Ordinal);
        Assert.Empty(_service.Simulate(Add("Autre", false), true).Recap.Warnings);
    }

    // --- Exécution ---

    [Fact]
    public async Task Desactivation_utilisateur_ecrite_verifiee_et_annulable()
    {
        var report = await Run(Add(), enable: false);
        Assert.Equal((ActionOutcome.Succeeded, VerificationState.Verified, 1), (report.Outcome, report.Verification.State, report.ProcessedCount));
        Assert.Equal(["RegistryUser|Discord=False"], _startup.Writes);
        Assert.Empty(_elevated.Requests);
        var entry = Assert.Single(_history.Appended);
        Assert.Equal((report.Id, HistoryKind.StartupChange), (entry.Id, entry.Kind));
        Assert.Equal(new StartupUndo("RegistryUser|Discord", true), UndoPayloads.ReadStartup(entry.Undo!));
    }

    [Fact]
    public async Task Une_entree_de_la_machine_passe_par_le_processus_administrateur()
    {
        var report = await Run(Add(source: StartupSource.RegistryMachine), enable: false);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Empty(_startup.Writes);
        Assert.Equal([new SetMachineStartupEntryRequest("RegistryMachine|Discord", false)], _elevated.Requests);
    }

    [Fact]
    public async Task Le_refus_uac_est_une_annulation_claire_sans_historique()
    {
        _elevated.Status = ElevatedStatus.Declined;
        var report = await Run(Add(source: StartupSource.RegistryMachine), enable: false);
        Assert.Equal(ActionOutcome.Cancelled, report.Outcome);
        Assert.Contains("refusé l'accord administrateur", report.Summary, StringComparison.Ordinal);
        Assert.Contains("Rien n'a été modifié", report.Summary, StringComparison.Ordinal);
        Assert.Empty(_history.Appended);
    }

    [Fact]
    public async Task Un_echec_administrateur_est_note_sans_possibilite_d_annuler()
    {
        _elevated.Status = ElevatedStatus.Failed;
        var report = await Run(Add(source: StartupSource.RegistryMachine), enable: false);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Equal("détail", Assert.Single(report.Issues).Reason);
        Assert.Null(Assert.Single(_history.Appended).Undo);
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(ArithmeticException))]
    public async Task Une_erreur_d_ecriture_donne_un_echec_verifie(Type type)
    {
        _startup.WriteError = (Exception)Activator.CreateInstance(type)!;
        var report = await Run(Add(), enable: false);
        Assert.Equal((ActionOutcome.Failed, VerificationState.Verified, 0), (report.Outcome, report.Verification.State, report.ProcessedCount));
        Assert.Contains("toujours activé", report.Verification.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Un_changement_non_garde_par_windows_est_un_echec()
    {
        _startup.IgnoresWrites = true;
        var report = await Run(Add(), enable: false);
        Assert.Equal((ActionOutcome.Failed, VerificationState.Mismatch), (report.Outcome, report.Verification.State));
        Assert.Null(Assert.Single(_history.Appended).Undo);
    }

    [Fact]
    public async Task Une_relecture_impossible_est_dite_mais_l_action_reste_annulable()
    {
        _startup.FailsFromRead = 2;
        var report = await Run(Add(), enable: false);
        Assert.Equal((ActionOutcome.Succeeded, VerificationState.NotVerifiable), (report.Outcome, report.Verification.State));
        Assert.Contains("n'a pas pu être relu", report.Summary, StringComparison.Ordinal);
        Assert.NotNull(Assert.Single(_history.Appended).Undo);
    }

    [Fact]
    public async Task Une_annulation_arrivee_apres_l_ecriture_est_reconnue_et_consignee()
    {
        _elevated.Error = new OperationCanceledException();
        var report = await Run(Add(source: StartupSource.RegistryMachine), enable: false);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.NotNull(Assert.Single(_history.Appended).Undo);
    }

    [Fact]
    public async Task Une_annulation_avant_l_ecriture_ne_modifie_rien()
    {
        var plan = _service.Simulate(Add(), false).Confirm();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ExecuteAsync(plan, new CancellationToken(true)));
        Assert.Empty(_startup.Writes);
    }

    [Fact]
    public async Task Si_la_situation_a_change_depuis_le_recapitulatif_rien_n_est_ecrit()
    {
        var entry = Add();
        Action[] changes =
        [
            () => _startup.Entries.Clear(),
            () => _startup.Entries[0] = entry with { IsEnabled = false },
            () => _startup.Entries[0] = entry with { Command = "autre.exe" },
            () => _startup.Entries[0] = entry with { Publisher = "ESET, spol. s r.o." },
        ];
        foreach (var change in changes)
        {
            _startup.Entries.Clear();
            _startup.Entries.Add(entry);
            var plan = _service.Simulate(entry, false).Confirm();
            change();
            var report = await _service.ExecuteAsync(plan, CancellationToken.None);
            Assert.Equal(ActionOutcome.Failed, report.Outcome);
            Assert.Contains("Rien n'a été modifié", report.Summary, StringComparison.Ordinal);
        }

        Assert.Empty(_startup.Writes);
        Assert.Empty(_history.Appended);
    }

    [Fact]
    public async Task Un_historique_impossible_a_ecrire_n_efface_pas_le_succes_mais_est_signale()
    {
        _history.FailsToWrite = true;
        var report = await Run(Add(), enable: false);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Equal("Historique", Assert.Single(report.Issues).Item);
    }
}
