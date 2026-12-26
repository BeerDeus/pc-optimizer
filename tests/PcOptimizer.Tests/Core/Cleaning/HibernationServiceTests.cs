using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;

namespace PcOptimizer.Tests.Core.Cleaning;

public class HibernationServiceTests
{
    private readonly FakeHibernation _probe = new();
    private readonly FakeElevatedClient _elevated = new();
    private readonly FakeHistory _history = new();

    private HibernationService Service => new(_probe, _elevated, _history);

    [Fact]
    public void Le_recapitulatif_annonce_les_consequences()
    {
        var recap = Service.Simulate(_probe.Status, enable: false).Recap;
        Assert.True(recap.CanConfirm);
        Assert.True(recap.RequiresElevation);
        Assert.Equal(Reversibility.Reversible, recap.Reversibility);
        Assert.Equal(8_000, recap.EstimatedGainBytes);
        Assert.Contains(recap.Lines, l => l.Label == "Démarrage rapide");
        Assert.Contains(recap.Warnings, w => w.Contains("Batterie vide", StringComparison.Ordinal));
        Assert.Contains(recap.Warnings, w => w.Contains("action batterie critique", StringComparison.Ordinal));
        var desktop = Service.Simulate(_probe.Status with { IsLaptop = false }, enable: false).Recap;
        Assert.Contains("Coupure de courant", Assert.Single(desktop.Warnings), StringComparison.Ordinal);
        Assert.Equal(3, Service.Simulate(_probe.Status with { IsLaptop = null }, enable: false).Recap.Warnings.Count);
    }

    [Fact]
    public void Demander_l_etat_actuel_est_bloque() =>
        Assert.False(Service.Simulate(_probe.Status, enable: true).Recap.CanConfirm);

    [Fact]
    public async Task Desactivation_verifiee_mesuree_et_annulable()
    {
        _elevated.Answer = _ =>
        {
            _probe.Status = new(false, 0, true);
            return new() { Status = ElevatedStatus.Succeeded };
        };
        var report = await Execute(enable: false);
        Assert.Equal((ActionOutcome.Succeeded, 8_000L), (report.Outcome, report.FreedBytes));
        Assert.Equal(VerificationState.Verified, report.Verification.State);
        var undo = Assert.Single(_history.Entries).Undo!;
        Assert.Equal(UndoKind.Hibernation, undo.Kind);
        Assert.True(HibernationService.ParseUndoPayload(undo.Payload));
        Assert.Equal(new SetHibernationRequest(false), Assert.Single(_elevated.Batches.Single()));
    }

    [Fact]
    public async Task Refus_administrateur_ne_change_rien()
    {
        _elevated.Answer = _ => new() { Status = ElevatedStatus.Declined };
        var report = await Execute(enable: false);
        Assert.Equal(ActionOutcome.Cancelled, report.Outcome);
        Assert.Contains("rien n'a été modifié", report.Summary, StringComparison.Ordinal);
        Assert.Null(report.FreedBytes);
        Assert.Null(Assert.Single(_history.Entries).Undo);
    }

    [Fact]
    public async Task Une_reponse_positive_sans_effet_reel_n_est_pas_crue()
    {
        var report = await Execute(enable: false);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Equal(VerificationState.Mismatch, report.Verification.State);
    }

    [Fact]
    public async Task Un_historique_en_panne_ne_fait_pas_passer_l_action_pour_ratee()
    {
        _history.Refuses = true;
        _elevated.Answer = _ =>
        {
            _probe.Status = new(false, null, true);
            return new() { Status = ElevatedStatus.Succeeded };
        };
        var report = await Execute(enable: false);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Null(report.FreedBytes);
        Assert.Equal("Historique", Assert.Single(report.Issues).Item);
    }

    [Fact]
    public async Task Le_gestionnaire_lance_la_bonne_commande_et_relit_l_etat()
    {
        var commands = new FakeCommands { OnRun = _ => _probe.Status = new(false, 0, true) };
        var handler = new HibernationHandler(commands, _probe);
        var response = await handler.HandleAsync(new SetHibernationRequest(false), null, default);
        Assert.Equal([SystemCommand.HibernationOff], commands.Commands);
        Assert.True(response.IsVerified);
        commands.ExitCode = 1;
        response = await handler.HandleAsync(new SetHibernationRequest(true), null, default);
        Assert.Equal(ElevatedStatus.Failed, response.Status);
    }

    private Task<ExecutionReport> Execute(bool enable) =>
        Service.ExecuteAsync(Service.Simulate(_probe.Status, enable).Confirm(), default);
}
