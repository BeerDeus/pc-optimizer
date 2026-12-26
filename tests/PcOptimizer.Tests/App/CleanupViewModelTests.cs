using PcOptimizer.App.Services;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class CleanupViewModelTests
{
    private readonly FakeServices _services = new(FakePcs.SlowAndFull);
    private readonly FakeDialogs _dialogs;
    private readonly OperationHost _operations;

    public CleanupViewModelTests()
    {
        _dialogs = new FakeDialogs(_services);
        _operations = new OperationHost(_services);
    }

    private FakeCleanup Cleanup => _services.Cleanup;

    [Fact]
    public async Task Rien_d_irreversible_n_est_coche_au_depart()
    {
        var screen = await AnalyzedAsync();
        Assert.Equal([CleanupCategoryId.BrowserCache, CleanupCategoryId.Thumbnails], Selected(screen));
        Assert.All(screen.Rows.Where(r => r.IsSelected), r => Assert.False(r.IsIrreversible));
        Assert.Equal("Nettoyer la sélection", screen.PrimaryAction!.Label);
    }

    [Fact]
    public async Task La_selection_conseillee_ajoute_les_temporaires_mais_ni_corbeille_ni_ancien_windows()
    {
        var screen = await AnalyzedAsync();
        screen.SelectRecommendedCommand.Execute(null);
        Assert.Equal(
            [CleanupCategoryId.UserTemp, CleanupCategoryId.WindowsTemp, CleanupCategoryId.BrowserCache, CleanupCategoryId.Thumbnails],
            Selected(screen));
        Assert.Contains("plus une taille inconnue", screen.SelectionText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task L_ancien_windows_se_mesure_avant_de_pouvoir_etre_choisi()
    {
        var screen = await AnalyzedAsync();
        var row = Row(screen, CleanupCategoryId.WindowsOld);
        row.IsSelected = true;
        Assert.False(row.IsSelected);
        Assert.Contains("fichiers personnels", row.Note, StringComparison.Ordinal);
        Assert.True(screen.MeasureCommand.CanExecute(null));

        await screen.MeasureCommand.ExecuteAsync(null);
        row = Row(screen, CleanupCategoryId.WindowsOld);
        Assert.True(row.CanSelect);
        Assert.False(row.IsSelected);
        Assert.StartsWith("Contient 214", row.PersonalFilesText, StringComparison.Ordinal);
        Assert.False(screen.MeasureCommand.CanExecute(null));

        // La mesure ne perd pas les choix déjà faits.
        Assert.Equal([CleanupCategoryId.BrowserCache, CleanupCategoryId.Thumbnails], Selected(screen));
    }

    [Fact]
    public async Task Une_categorie_bloquee_ne_peut_pas_etre_cochee()
    {
        var screen = await AnalyzedAsync();
        var row = Row(screen, CleanupCategoryId.WindowsUpdateCache);
        row.IsSelected = true;
        Assert.False(row.IsSelected);
        Assert.Contains("mise à jour", row.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task La_jauge_montre_la_part_recuperable()
    {
        var screen = Create();
        await screen.ActivateAsync();
        Assert.Single(screen.Gauge!.Segments);
        await screen.AnalyzeCommand.ExecuteAsync(null);
        var marked = Assert.Single(screen.Gauge!.Segments, s => s.Tone == GaugeTone.Marked);
        Assert.Equal((1310L + 96) * 1024 * 1024, marked.Bytes);
        foreach (var row in screen.Rows)
        {
            row.IsSelected = false;
        }

        Assert.Single(screen.Gauge.Segments);
        Assert.False(screen.CleanCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rien_n_est_execute_sans_confirmation()
    {
        _dialogs.Confirms = false;
        var screen = await AnalyzedAsync();
        await screen.CleanCommand.ExecuteAsync(null);
        Assert.Single(_dialogs.Shown);
        Assert.Empty(Cleanup.Executed);
        Assert.Equal(1, Cleanup.AnalysisCount);
    }

    [Fact]
    public async Task Apres_le_nettoyage_les_tailles_sont_mesurees_de_nouveau()
    {
        var screen = await AnalyzedAsync();
        await screen.CleanCommand.ExecuteAsync(null);
        Assert.Equal([CleanupCategoryId.BrowserCache, CleanupCategoryId.Thumbnails], Cleanup.Executed.Single().Categories.Select(c => c.Category.Id));
        Assert.Equal(2, Cleanup.AnalysisCount);
        Assert.StartsWith("Supprimer 1,4", _dialogs.Shown[0].ConfirmLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Le_plan_execute_est_celui_du_dernier_choix_de_point_de_restauration()
    {
        var screen = await AnalyzedAsync();
        await screen.MeasureCommand.ExecuteAsync(null);
        Row(screen, CleanupCategoryId.ComponentStore).IsSelected = true;
        _dialogs.Before = async dialog =>
        {
            Assert.True(dialog.OffersRestorePoint);
            Assert.True(dialog.CreateRestorePoint); // réglage par défaut
            dialog.CreateRestorePoint = false;
            await Wait.UntilAsync(() => !dialog.IsRefreshing);
        };
        await screen.CleanCommand.ExecuteAsync(null);
        Assert.Equal([true, false], Cleanup.SimulatedRestorePoints);
        Assert.False(Cleanup.Executed.Single().CreateRestorePoint);
    }

    [Fact]
    public async Task Un_recapitulatif_bloque_n_execute_rien()
    {
        Cleanup.Blockers = ["Le disque de Windows annonce une panne."];
        var screen = await AnalyzedAsync();
        await screen.CleanCommand.ExecuteAsync(null);
        Assert.Empty(Cleanup.Executed);
    }

    [Fact]
    public async Task Un_disque_en_panne_est_signale_avant_le_recapitulatif()
    {
        var failing = FakePcs.FailingDisk.Snapshot;
        _services.Pc = FakePcs.FailingDisk with
        {
            Snapshot = failing with { Volumes = [.. failing.Volumes.Select(v => v with { DiskNumbers = [1] })] },
        };
        var screen = Create();
        await screen.ActivateAsync();
        Assert.Equal(NoticeKind.Blocking, screen.DiskAlert!.Kind);
    }

    [Fact]
    public async Task Annulation_de_l_analyse()
    {
        Cleanup.Gate = new TaskCompletionSource();
        var screen = Create();
        var run = screen.AnalyzeCommand.ExecuteAsync(null);
        Assert.Null(screen.PrimaryAction);
        _operations.CancelCommand.Execute(null);
        await run;
        Assert.True(screen.ShowEmptyState);
        Assert.Contains("Rien n'a été supprimé", screen.Notice!.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "Désactiver…")]
    [InlineData(false, "Réactiver…")]
    [InlineData(null, null)]
    public async Task L_hibernation_a_sa_propre_action(bool? enabled, string? label)
    {
        Cleanup.Status = new HibernationStatus(enabled, 1024, null);
        var screen = Create();
        await screen.ActivateAsync();
        Assert.Equal(label, screen.HibernationActionLabel);
        Assert.Equal(label is not null, screen.ChangeHibernationCommand.CanExecute(null));
    }

    [Fact]
    public async Task Changer_l_hibernation_relit_l_etat_reel()
    {
        var screen = Create();
        await screen.ActivateAsync();
        await screen.ChangeHibernationCommand.ExecuteAsync(null);
        Assert.Equal("Réactiver…", screen.HibernationActionLabel);
        Assert.Null(screen.HibernationSize);
        Assert.Equal(Reversibility.Reversible, _dialogs.Shown.Single().Recap.Reversibility);
    }

    private static IEnumerable<CleanupCategoryId> Selected(CleanupViewModel screen) =>
        screen.Rows.Where(r => r.IsSelected).Select(r => r.Category.Id);

    private static CleanupRow Row(CleanupViewModel screen, CleanupCategoryId id) => screen.Rows.Single(r => r.Category.Id == id);

    private async Task<CleanupViewModel> AnalyzedAsync()
    {
        var screen = Create();
        await screen.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(screen.HasResult);
        return screen;
    }

    private CleanupViewModel Create() => new(
        Cleanup, Cleanup, _services, _dialogs, new AppSettingsService(_services, _services), _operations, _services);
}
