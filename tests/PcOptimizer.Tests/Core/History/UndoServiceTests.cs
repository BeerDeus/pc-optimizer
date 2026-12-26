using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Startup;
using PcOptimizer.Tests.Core.Startup;

namespace PcOptimizer.Tests.Core.History;

public class UndoServiceTests
{
    private readonly MemoryHistoryStore _history = new();
    private readonly ManualTime _time = new();
    private readonly FakeStartup _startup = new();
    private readonly StartupService _startupService;
    private readonly FakeHibernation _hibernation = new();
    private readonly FakeMove _move = new();
    private readonly UndoService _service;

    public UndoServiceTests()
    {
        _startupService = new(_startup, _startup, new FakeElevated(_startup), _history, _time);
        _service = new(_history, _startupService, _hibernation, _move, _time);
    }

    private HistoryEntry Record(UndoToken? undo, HistoryKind kind = HistoryKind.Move)
    {
        var entry = Entries.Create("Action", kind, undo: undo);
        _history.Append(entry);
        return entry;
    }

    private async Task<ExecutionReport> Undo(HistoryEntry entry)
    {
        var simulation = await _service.SimulateAsync(entry, CancellationToken.None);
        return await _service.ExecuteAsync(simulation.Confirm(), null, CancellationToken.None);
    }

    private HistoryEntry Stored(HistoryEntry entry) => _history.Load().Single(e => e.Id == entry.Id);

    [Fact]
    public void Seule_une_action_reussie_lisible_et_non_annulee_est_annulable()
    {
        var token = UndoPayloads.ForHibernation(true);
        Assert.True(_service.CanUndo(Entries.Create(undo: token)));
        Assert.True(_service.CanUndo(Entries.Create(outcome: ActionOutcome.Partial, undo: token)));
        Assert.False(_service.CanUndo(Entries.Create()));
        Assert.False(_service.CanUndo(Entries.Create(outcome: ActionOutcome.Failed, undo: token)));
        Assert.False(_service.CanUndo(Entries.Create(undo: token) with { UndoneAt = _time.Now }));
        Assert.False(_service.CanUndo(Entries.Create(undo: token with { Payload = "abîmé" })));
        Assert.False(_service.CanUndo(Entries.Create(undo: token with { Kind = (UndoKind)99 })));
    }

    [Theory]
    [InlineData(UndoKind.StartupChange, "{}")]
    [InlineData(UndoKind.StartupChange, "{\"entryId\":\"\",\"restoreEnabled\":true}")]
    [InlineData(UndoKind.StartupChange, "{\"entryId\":null,\"restoreEnabled\":true}")]
    [InlineData(UndoKind.Hibernation, "On")]
    [InlineData(UndoKind.Hibernation, "")]
    [InlineData(UndoKind.MoveRollback, "00000000-0000-0000-0000-000000000000")]
    [InlineData((UndoKind)99, "on")]
    [InlineData(UndoKind.MoveRollback, "")]
    public void Un_contenu_incomplet_n_est_pas_devine(UndoKind kind, string payload) =>
        Assert.False(UndoPayloads.IsReadable(new(kind, payload)));

    // --- Démarrage ---

    [Fact]
    public async Task Annuler_un_changement_de_demarrage_remet_l_etat_marque_l_entree_et_note_une_seule_annulation()
    {
        _startup.Entries.Add(new() { Id = "RegistryUser|Discord", Name = "Discord", Source = StartupSource.RegistryUser, IsEnabled = true });
        var disable = _startupService.Simulate(_startup.Entries[0], false);
        await _startupService.ExecuteAsync(disable.Confirm(), CancellationToken.None);
        var original = Assert.Single(_history.Load());

        var report = await Undo(original);

        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.True(_startup.Entries[0].IsEnabled);
        Assert.Equal(_time.Now, Stored(original).UndoneAt);
        Assert.Equal(2, _history.Load().Count);
        var undo = Assert.Single(_history.Load(), e => e.Kind == HistoryKind.Undo);
        Assert.Equal("Annuler : Désactiver Discord au démarrage", undo.Title);
        Assert.Null(undo.Undo);
    }

    [Fact]
    public async Task Un_programme_disparu_ou_deja_remis_est_bloque_avec_la_raison()
    {
        var entry = Record(UndoPayloads.ForStartup("RegistryUser|Discord", true), HistoryKind.StartupChange);
        var missing = await _service.SimulateAsync(entry, CancellationToken.None);
        Assert.Contains("n'est plus dans la liste", Assert.Single(missing.Recap.Blockers), StringComparison.Ordinal);

        _startup.Entries.Add(new() { Id = "RegistryUser|Discord", Name = "Discord", Source = StartupSource.RegistryUser, IsEnabled = true });
        var already = await _service.SimulateAsync(entry, CancellationToken.None);
        Assert.Contains("déjà activé", Assert.Single(already.Recap.Blockers), StringComparison.Ordinal);
    }

    // --- Mise en veille prolongée ---

    [Fact]
    public async Task Annuler_la_mise_en_veille_prolongee_passe_par_son_service()
    {
        var entry = Record(UndoPayloads.ForHibernation(true), HistoryKind.Hibernation);
        var simulation = await _service.SimulateAsync(entry, CancellationToken.None);
        Assert.True(simulation.Recap.RequiresElevation);
        Assert.Empty(_hibernation.Executed);
        await _service.ExecuteAsync(simulation.Confirm(), null, CancellationToken.None);
        Assert.Equal([true], _hibernation.Executed);
        Assert.NotNull(Stored(entry).UndoneAt);
    }

    [Fact]
    public async Task La_mise_en_veille_deja_remise_est_bloquee()
    {
        _hibernation.Enabled = true;
        var simulation = await _service.SimulateAsync(Record(UndoPayloads.ForHibernation(true)), CancellationToken.None);
        Assert.Contains("déjà activée", Assert.Single(simulation.Recap.Blockers), StringComparison.Ordinal);
    }

    // --- Déplacement ---

    [Fact]
    public async Task Le_recapitulatif_du_retour_en_arriere_est_repris_en_entier()
    {
        _move.Recap = _move.Recap with
        {
            Warnings = ["2 fichiers créés depuis resteront sur D:"],
            Lines = [new("Dossier", "Documents")],
            Risk = RiskLevel.Medium,
            SuggestRestorePoint = true,
        };
        var recap = (await _service.SimulateAsync(Record(UndoPayloads.ForMove(_move.JobId)), CancellationToken.None)).Recap;
        Assert.Equal(_move.Recap with { Title = "Annuler : Action" }, recap);
        Assert.Equal(0, _move.Rollbacks);
    }

    [Fact]
    public async Task Un_blocage_du_deplacement_empeche_de_confirmer_l_annulation()
    {
        _move.Recap = _move.Recap with { Blockers = ["Le disque D: est débranché."] };
        var simulation = await _service.SimulateAsync(Record(UndoPayloads.ForMove(_move.JobId)), CancellationToken.None);
        Assert.Equal(["Le disque D: est débranché."], simulation.Recap.Blockers);
        Assert.Throws<InvalidOperationException>(simulation.Confirm);
    }

    [Fact]
    public async Task Un_retour_en_arriere_reussi_garde_les_mesures_du_service()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        _move.During = report => _history.Append(Entries.Create("Retour", HistoryKind.MoveRolledBack) with
        {
            Id = report.Id, FreeBefore = new Dictionary<string, long> { [@"C:\"] = 5 },
        });
        await Undo(entry);
        Assert.Equal((1, 2), (_move.Rollbacks, _history.Load().Count));
        var undo = Assert.Single(_history.Load(), e => e.Kind == HistoryKind.Undo);
        Assert.Equal(5, undo.FreeBefore![@"C:\"]);
    }

    [Theory]
    [InlineData(ActionOutcome.Failed, true)]
    [InlineData(ActionOutcome.Partial, true)]
    [InlineData(ActionOutcome.Cancelled, false)]
    public async Task Sans_succes_complet_l_action_d_origine_reste_annulable(ActionOutcome outcome, bool recorded)
    {
        _move.Outcome = outcome;
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        var report = await Undo(entry);
        Assert.Equal(outcome, report.Outcome);
        Assert.Null(Stored(entry).UndoneAt);
        Assert.Equal(recorded, _history.Load().Any(e => e.Kind == HistoryKind.Undo && e.Outcome == outcome));
    }

    [Fact]
    public async Task Une_erreur_du_service_ne_marque_rien()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        _move.During = _ => throw new IOException("x");
        await Assert.ThrowsAsync<IOException>(() => Undo(entry));
        Assert.Null(Stored(entry).UndoneAt);
        Assert.Single(_history.Load());
    }

    // --- Protections ---

    [Fact]
    public async Task Une_entree_perimee_a_l_ecran_mais_deja_annulee_est_bloquee()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        _history.MarkUndone(entry.Id, _time.Now);
        var simulation = await _service.SimulateAsync(entry, CancellationToken.None);
        Assert.Contains("déjà été annulée", Assert.Single(simulation.Recap.Blockers), StringComparison.Ordinal);
        Assert.Equal(0, _move.Simulations);
    }

    [Fact]
    public async Task Deux_annulations_confirmees_ne_s_executent_qu_une_fois()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        var first = (await _service.SimulateAsync(entry, CancellationToken.None)).Confirm();
        var second = (await _service.SimulateAsync(entry, CancellationToken.None)).Confirm();
        await _service.ExecuteAsync(first, null, CancellationToken.None);
        var report = await _service.ExecuteAsync(second, null, CancellationToken.None);
        Assert.Equal((ActionOutcome.Failed, 1), (report.Outcome, _move.Rollbacks));
    }

    [Fact]
    public async Task Une_action_sans_annulation_possible_le_dit()
    {
        var simulation = await _service.SimulateAsync(Record(null), CancellationToken.None);
        Assert.Equal(["Cette action ne peut pas être annulée."], simulation.Recap.Blockers);
    }

    [Fact]
    public async Task Un_plan_fabrique_ailleurs_n_execute_rien()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        var forged = new Simulation<UndoPlan>(new(entry), new() { Title = "t", Description = "d" }).Confirm();
        var report = await _service.ExecuteAsync(forged, null, CancellationToken.None);
        Assert.Equal((ActionOutcome.Failed, 0), (report.Outcome, _move.Rollbacks));
    }

    [Fact]
    public async Task Une_simulation_perimee_n_execute_rien()
    {
        var simulation = await _service.SimulateAsync(Record(UndoPayloads.ForMove(_move.JobId)), CancellationToken.None);
        _time.Now += TimeSpan.FromHours(1);
        Assert.Throws<PlanExpiredException>(simulation.Confirm);
        Assert.Equal(0, _move.Rollbacks);
    }

    [Fact]
    public async Task Un_historique_impossible_a_ecrire_est_signale_sans_cacher_le_resultat()
    {
        var entry = Record(UndoPayloads.ForMove(_move.JobId));
        _history.FailsToWrite = true;
        var report = await Undo(entry);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item == "Historique");
    }

    private static ExecutionReport Report(ActionOutcome outcome) => new()
    {
        Title = "interne", Outcome = outcome, Summary = "fait", Verification = new(VerificationState.Verified, "ok"),
    };

    private sealed class FakeHibernation : IHibernationService
    {
        public bool Enabled { get; set; }

        public List<bool> Executed { get; } = [];

        public Task<HibernationStatus> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new HibernationStatus(Enabled, null, false));

        public Simulation<HibernationPlan> Simulate(HibernationStatus status, bool enable) =>
            new(new(enable), new() { Title = "t", Description = "d", RequiresElevation = true });

        public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<HibernationPlan> plan, CancellationToken cancellationToken)
        {
            Executed.Add(plan.Consume().Enable);
            return Task.FromResult(Report(ActionOutcome.Succeeded));
        }
    }

    private sealed class FakeMove : IMoveService
    {
        public Guid JobId { get; } = Guid.NewGuid();

        public ActionRecap Recap { get; set; } = new() { Title = "Revenir en arrière", Description = "d" };

        public ActionOutcome Outcome { get; set; } = ActionOutcome.Succeeded;

        public Action<ExecutionReport>? During { get; set; }

        public int Simulations { get; private set; }

        public int Rollbacks { get; private set; }

        public Task<Simulation<RollbackPlan>> SimulateRollbackAsync(Guid jobId, CancellationToken cancellationToken)
        {
            Assert.Equal(JobId, jobId);
            Simulations++;
            return Task.FromResult(new Simulation<RollbackPlan>(new(jobId), Recap));
        }

        public Task<ExecutionReport> RollbackAsync(ConfirmedPlan<RollbackPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Assert.Equal(JobId, plan.Consume().JobId);
            Rollbacks++;
            var report = Report(Outcome);
            During?.Invoke(report);
            return Task.FromResult(report);
        }

        public IReadOnlyList<KnownFolder> ListKnownFolders() => throw new NotSupportedException();

        public Task<IReadOnlyList<MoveTarget>> ListTargetsAsync(string sourcePath, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Simulation<MovePlan>> SimulateAsync(MoveRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<MovePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<MoveJob>> ListOpenJobsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Simulation<ClosePlan>> SimulateCloseAsync(Guid jobId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ExecutionReport> CloseAsync(ConfirmedPlan<ClosePlan> plan, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ExecutionReport> ResumeAsync(Guid jobId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Simulation<FinalizePlan>> SimulateFinalizeAsync(Guid jobId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ExecutionReport> FinalizeAsync(ConfirmedPlan<FinalizePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
