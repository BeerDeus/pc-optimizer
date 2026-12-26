using System.IO;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class HomeViewModelTests
{
    private readonly FakeServices _services = new(FakePcs.SlowAndFull);
    private readonly FakeNavigation _navigation = new(ScreenId.Home, ScreenId.Diagnostic, ScreenId.Cleanup);
    private readonly FakeNavigation _withMove = new(ScreenId.Home, ScreenId.Move);

    [Fact]
    public async Task Montre_les_disques_sans_attendre_une_analyse()
    {
        var home = Create();
        await home.ActivateAsync();
        Assert.Equal(["Disque C:", "Disque D:"], home.Gauges.Select(g => g.Title));
        Assert.Equal("Le disque C: est presque plein", home.Headline);
        Assert.False(home.HasActions);
        Assert.Equal("Analyser mon PC", home.PrimaryAction!.Label);
    }

    [Fact]
    public async Task Alerte_des_le_lancement_si_un_disque_annonce_une_panne()
    {
        _services.Pc = FakePcs.FailingDisk;
        var home = Create();
        await home.ActivateAsync();
        Assert.Equal(NoticeKind.Blocking, home.DiskAlert!.Kind);
        Assert.Contains("D: et F:", home.DiskAlert.Text, StringComparison.Ordinal);
        Assert.Null(home.DiskAlert.DismissCommand);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Signale_un_lancement_en_administrateur_inutile(bool elevated)
    {
        _services.IsElevated = elevated;
        Assert.Equal(elevated, Create().IsElevated);
    }

    [Fact]
    public async Task Disques_illisibles_l_ecran_l_explique_et_l_analyse_reste_possible()
    {
        _services.StorageError = new IOException("refus");
        var home = Create();
        await home.ActivateAsync();
        Assert.False(home.HasGauges);
        Assert.NotNull(home.GaugesMessage);
        Assert.Single(_services.Errors);
        Assert.NotNull(home.PrimaryAction);
    }

    [Fact]
    public async Task Apres_l_analyse_montre_le_verdict_et_les_actions()
    {
        var home = Create();
        await home.ActivateAsync();
        await RunAsync(home);
        Assert.Equal(_services.Pc.Verdict.Headline, home.Headline);
        Assert.Equal([1, 2, 3], home.Actions.Select(a => a.Rank));
        Assert.Equal("Analyser à nouveau", home.PrimaryAction!.Label);

        // « Gain estimé » annonce des octets mesurés, jamais une promesse.
        Assert.DoesNotContain(home.Actions, a => a.Action.GainText?.Contains("Gain estimé", StringComparison.Ordinal) == true);

        var cleanup = home.Actions.Single(a => a.Action.Screen == SuggestedScreen.Cleanup);
        Assert.Equal("Ouvrir le nettoyage", cleanup.OpenLabel);
        home.OpenCommand.Execute(cleanup);
        Assert.Equal(ScreenId.Cleanup, _navigation.Current);
    }

    [Fact]
    public async Task Une_action_vers_un_ecran_absent_reste_affichee_sans_bouton()
    {
        _services.Pc = FakePcs.SlowAndFull with { Actions = [new("Déplacer", "Phrase.", null, SuggestedScreen.Move)] };
        var home = Create();
        await RunAsync(home);
        Assert.Null(home.Actions.Single().OpenLabel);
    }

    [Fact]
    public async Task Montre_trois_actions_au_plus()
    {
        var many = Enumerable.Range(1, 7).Select(i => new SuggestedAction($"Action {i}", "Phrase.", null, SuggestedScreen.None)).ToList();
        _services.Pc = FakePcs.SlowAndFull with { Actions = many };
        var home = Create();
        await RunAsync(home);
        Assert.Equal(["Action 1", "Action 2", "Action 3"], home.Actions.Select(a => a.Action.Title));
    }

    [Fact]
    public async Task Pendant_l_analyse_aucun_bouton_principal_puis_annulation()
    {
        _services.CollectGate = new TaskCompletionSource();
        var operations = new OperationHost(_services);
        var home = Create(operations);
        await home.ActivateAsync();
        var run = home.AnalyzeCommand.ExecuteAsync(null);
        Assert.Null(home.PrimaryAction);
        Assert.Contains("Analyse en cours", home.Summary, StringComparison.Ordinal);

        operations.CancelCommand.Execute(null);
        await run;
        Assert.Equal(NoticeKind.Information, home.Notice!.Kind);
        Assert.False(home.IsAnalyzed);
        Assert.Equal("Analyser mon PC", home.PrimaryAction!.Label);
        Assert.Empty(_services.Errors);
    }

    [Fact]
    public async Task Une_analyse_en_erreur_est_journalisee_et_peut_etre_relancee()
    {
        _services.CollectError = new InvalidOperationException("WMI");
        var home = Create();
        await RunAsync(home);
        Assert.Equal(NoticeKind.Warning, home.Notice!.Kind);
        Assert.Single(_services.Errors);

        _services.CollectError = null;
        await RunAsync(home);
        Assert.Null(home.Notice);
        Assert.True(home.IsAnalyzed);
    }

    [Fact]
    public async Task Revenir_sur_l_ecran_ne_rejoue_pas_les_jauges_inchangees()
    {
        var home = Create();
        await home.ActivateAsync();
        var before = home.Gauges;
        await home.ActivateAsync();
        Assert.Same(before, home.Gauges);
        Assert.Equal(2, _services.StorageReads);
    }

    [Theory]
    [InlineData("interrompu", NoticeKind.Warning)]
    [InlineData("attend votre confirmation", NoticeKind.Information)]
    [InlineData("doit être vérifié", NoticeKind.Warning)]
    [InlineData(null, NoticeKind.Information)]
    public async Task Un_deplacement_ouvert_est_signale_des_l_accueil(string? text, NoticeKind kind)
    {
        // Le cas le plus grave l'emporte.
        _services.Moves.Jobs.AddRange(text switch
        {
            "interrompu" => [FakeMoves.Awaiting, FakeMoves.Interrupted],
            "attend votre confirmation" => [FakeMoves.Awaiting],
            "doit être vérifié" => [FakeMoves.Interrupted, FakeMoves.Damaged],
            _ => [],
        });
        var home = Create(navigation: _withMove);
        await home.ActivateAsync();
        if (text is null)
        {
            Assert.Null(home.MoveAlert);
            return;
        }

        Assert.Equal(kind, home.MoveAlert!.Kind);
        Assert.Contains(text, home.MoveAlert.Text, StringComparison.Ordinal);
        home.MoveAlert.ActionCommand!.Execute(null);
        Assert.Equal(ScreenId.Move, _withMove.Current);
    }

    private static Task RunAsync(HomeViewModel home) => home.AnalyzeCommand.ExecuteAsync(null);

    private HomeViewModel Create(OperationHost? operations = null, FakeNavigation? navigation = null) => new(
        _services,
        _services,
        new DiagnosticSession(_services, _services, _services, operations ?? new OperationHost(_services)),
        navigation ?? _navigation,
        _services,
        _services.Moves,
        _services);
}

internal sealed class FakeNavigation(params ScreenId[] available) : INavigationService
{
    public ScreenId? Current { get; private set; }

    public bool CanNavigate(ScreenId id) => available.Contains(id);

    public void Navigate(ScreenId id) => Current = id;
}
