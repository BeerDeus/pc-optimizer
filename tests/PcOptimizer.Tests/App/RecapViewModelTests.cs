using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class RecapViewModelTests
{
    private readonly FakeServices _log = new();
    private int _executions;

    [Fact]
    public async Task Irreversible_impossible_a_confirmer_sans_la_case()
    {
        var recap = Create(new ActionRecap { Title = "Supprimer", Description = "…", Reversibility = Reversibility.Irreversible });
        Assert.True(recap.NeedsAcknowledgement);
        Assert.True(recap.MissesAcknowledgement);
        Assert.False(recap.ConfirmCommand.CanExecute(null));
        Assert.Equal("Définitif : impossible à annuler", recap.ReversibilityText);

        recap.IsAcknowledged = true;
        Assert.True(recap.ConfirmCommand.CanExecute(null));
        await recap.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(1, _executions);
        Assert.Equal(RecapStage.Finished, recap.Stage);
    }

    [Fact]
    public void Bloque_impossible_a_confirmer_meme_avec_la_case()
    {
        var recap = Create(new ActionRecap
        {
            Title = "Supprimer",
            Description = "…",
            Reversibility = Reversibility.Irreversible,
            Blockers = ["Le disque annonce une panne."],
        });
        recap.IsAcknowledged = true;
        Assert.False(recap.ConfirmCommand.CanExecute(null));
        Assert.False(recap.NeedsAcknowledgement);
        Assert.Equal("Fermer", recap.CancelLabel);
    }

    [Theory]
    [InlineData(Reversibility.Reversible, "Vous pourrez annuler depuis l'Historique")]
    [InlineData(Reversibility.Regenerated, "Se recrée tout seul")]
    public void Une_action_annulable_ne_demande_pas_la_case(Reversibility reversibility, string text)
    {
        var recap = Create(new ActionRecap { Title = "Désactiver", Description = "…", Reversibility = reversibility });
        Assert.Equal(text, recap.ReversibilityText);
        Assert.False(recap.NeedsAcknowledgement);
        Assert.True(recap.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task Renoncer_n_execute_rien()
    {
        var recap = Create(new ActionRecap { Title = "Désactiver", Description = "…" });
        recap.CloseCommand.Execute(null);
        Assert.Null(await recap.Closed);
        Assert.Equal(0, _executions);
    }

    [Fact]
    public async Task Impossible_de_fermer_ou_de_confirmer_deux_fois_pendant_l_action()
    {
        var release = new TaskCompletionSource();
        var recap = new RecapViewModel(Recaps.Running(release), _log);
        var run = recap.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(RecapStage.Running, recap.Stage);
        Assert.False(recap.CloseCommand.CanExecute(null));
        Assert.False(recap.ConfirmCommand.CanExecute(null));
        Assert.True(recap.Operation.CancelCommand.CanExecute(null));
        release.SetResult();
        await run;
        recap.CloseCommand.Execute(null);
        Assert.NotNull(await recap.Closed);
    }

    [Fact]
    public async Task Annuler_pendant_l_action_le_dit_sans_pretendre_que_rien_n_est_fait()
    {
        var recap = new RecapViewModel(Recaps.Running(new TaskCompletionSource()), _log);
        var run = recap.ConfirmCommand.ExecuteAsync(null);
        recap.Operation.CancelCommand.Execute(null);
        await run;
        Assert.Equal(RecapStage.Failed, recap.Stage);
        Assert.Contains("déjà fait", recap.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_erreur_pendant_l_action_est_expliquee_et_journalisee()
    {
        var recap = new RecapViewModel(Recaps.Failing, _log);
        await recap.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(RecapStage.Failed, recap.Stage);
        Assert.Single(_log.Errors);
        recap.CloseCommand.Execute(null);
        Assert.Null(await recap.Closed);
    }

    [Fact]
    public async Task Une_simulation_perimee_demande_de_recommencer()
    {
        var time = new ShiftedTime();
        var simulation = new Simulation<object>(new object(), new ActionRecap { Title = "Supprimer", Description = "…" }, time);
        var recap = new RecapViewModel(RecapRequest.Create(simulation, "Supprimer", (_, _, _) => throw new InvalidOperationException("exécuté")), _log);
        time.Offset = Simulation<object>.Validity + TimeSpan.FromMinutes(1);
        await recap.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal(new PlanExpiredException().Message, recap.ErrorMessage);
    }

    [Fact]
    public async Task Changer_le_point_de_restauration_refait_la_simulation_et_decoche_la_case()
    {
        var recap = new RecapViewModel(Recaps.Irreversible, _log);
        var before = recap.Recap;
        recap.IsAcknowledged = true;
        Assert.True(recap.OffersRestorePoint);
        recap.CreateRestorePoint = false;
        await Wait.UntilAsync(() => !recap.IsRefreshing);
        Assert.False(recap.CreateRestorePoint);
        Assert.NotSame(before, recap.Recap);
        Assert.False(recap.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task Simulation_impossible_a_refaire_rien_n_est_confirmable()
    {
        var simulation = new Simulation<object>(new object(), new ActionRecap { Title = "Supprimer", Description = "…", SuggestRestorePoint = true });
        var request = RecapRequest.Create(
            simulation,
            "Supprimer",
            (_, _, _) => throw new InvalidOperationException("exécuté"),
            restorePointChanged: (_, _) => Task.FromException<RecapRequest>(new InvalidOperationException("échec")));
        var recap = new RecapViewModel(request, _log) { CreateRestorePoint = true };
        await Wait.UntilAsync(() => !recap.IsRefreshing);
        Assert.Equal(RecapStage.Failed, recap.Stage);
        Assert.False(recap.ConfirmCommand.CanExecute(null));
    }

    private RecapViewModel Create(ActionRecap recap) => new(
        Recaps.Create(recap, "Confirmer", (_, _) =>
        {
            _executions++;
            return Task.FromResult(new ExecutionReport
            {
                Title = "Terminé",
                Outcome = ActionOutcome.Succeeded,
                Summary = "Terminé.",
                Verification = new(VerificationState.Verified, "Vérifié."),
            });
        }),
        _log);

    private sealed class ShiftedTime : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }
}
