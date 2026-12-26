using System.IO;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Startup;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public sealed class DiagnosticViewModelTests : IDisposable
{
    private readonly FakeServices _services = new(FakePcs.SlowAndFull);
    private readonly FakeNavigation _navigation = new(ScreenId.Home, ScreenId.Diagnostic, ScreenId.Cleanup);
    private readonly string _directory = Directory.CreateTempSubdirectory("pcopt-export-").FullName;

    [Fact]
    public void Sans_analyse_l_ecran_explique_et_rien_n_est_exportable()
    {
        var screen = Create();
        Assert.True(screen.ShowEmptyState);
        Assert.Equal("Analyser mon PC", screen.PrimaryAction!.Label);
        Assert.False(screen.ExportHtmlCommand.CanExecute(null));
        Assert.False(screen.ExportJsonCommand.CanExecute(null));
        Assert.False(screen.ReadMoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Dit_franchement_que_la_cause_est_materielle()
    {
        var screen = await AnalyzedAsync();
        Assert.Contains("matérielle", screen.HardwareNotice!.Text, StringComparison.Ordinal);

        _services.Pc = FakePcs.Healthy;
        await screen.AnalyzeCommand.ExecuteAsync(null);
        Assert.Null(screen.HardwareNotice);
        Assert.Equal("Votre PC va bien", screen.Headline);
    }

    [Fact]
    public async Task Relie_les_disques_a_leurs_lettres()
    {
        var disk = Assert.Single((await AnalyzedAsync()).Disks);
        Assert.Equal("TOSHIBA MQ01ABD100", disk.Name);
        Assert.Contains("Disque dur classique (lent)", disk.Description, StringComparison.Ordinal);
        Assert.Contains("C: 18", disk.Contents, StringComparison.Ordinal);
        Assert.Contains("D: 287", disk.Contents, StringComparison.Ordinal);
        Assert.Equal("À surveiller", disk.HealthText);
    }

    [Fact]
    public async Task Une_donnee_absente_s_affiche_inconnu_jamais_zero()
    {
        _services.Pc = new FakePc(
            new DiagnosticSnapshot
            {
                TakenAt = DateTimeOffset.UnixEpoch,
                Disks = [new PhysicalDisk { Number = 0 }],
                Processes = [new ProcessUsage { Name = "test" }],
                StartupEntries = null,
            },
            FakePcs.Healthy.Verdict,
            []);
        var screen = await AnalyzedAsync();
        Assert.Equal(
            ["Inconnu", "Inconnu", "Inconnu", "Inconnu", "Inconnu"],
            screen.Facts.Select(f => f.Value));
        var process = Assert.Single(screen.Processes);
        Assert.Equal(("Inconnu", "Inconnu", "Inconnu"), (process.Cpu, process.Memory, process.Disk));
        Assert.Equal(("Disque 1", "État inconnu"), (screen.Disks[0].Name, screen.Disks[0].HealthText));
        Assert.Equal("La liste des programmes au démarrage n'a pas pu être lue.", screen.StartupSummary);
    }

    [Fact]
    public async Task Une_liste_de_demarrage_vide_n_est_pas_une_liste_illisible()
    {
        _services.Pc = FakePcs.Healthy with { Snapshot = FakePcs.Healthy.Snapshot with { StartupEntries = Array.Empty<StartupEntry>() } };
        Assert.Equal("Aucun programme ne se lance avec Windows.", (await AnalyzedAsync()).StartupSummary);
    }

    [Fact]
    public async Task Un_bouton_ne_mene_qu_a_un_ecran_livre()
    {
        _services.Pc = FakePcs.FailingDisk; // renvoie vers l'Espace disque, non livré ici
        Assert.All((await AnalyzedAsync()).Findings, f => Assert.Null(f.OpenLabel));

        _services.Pc = FakePcs.SlowAndFull;
        var screen = await AnalyzedAsync();
        var item = Assert.Single(screen.Findings, f => f.OpenLabel is not null);
        screen.OpenCommand.Execute(item);
        Assert.Equal(ScreenId.Cleanup, _navigation.Current);
    }

    [Fact]
    public async Task Annuler_garde_les_resultats_precedents()
    {
        var operations = new OperationHost(_services);
        var screen = Create(operations);
        await screen.AnalyzeCommand.ExecuteAsync(null);
        _services.CollectGate = new TaskCompletionSource();
        var second = screen.AnalyzeCommand.ExecuteAsync(null);
        Assert.Null(screen.PrimaryAction);
        Assert.False(screen.ReadMoreCommand.CanExecute(null));
        operations.CancelCommand.Execute(null);
        await second;
        Assert.True(screen.HasResult);
        Assert.Contains("analyse précédente", screen.Notice!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lire_plus_de_details_ajoute_les_mesures_et_ne_demande_qu_une_lecture()
    {
        _services.Deep = new DeepDiagnostics
        {
            CpuTemperatureCelsius = 71,
            DiskHealthByNumber = new Dictionary<int, DiskHealth> { [0] = new() { State = HealthState.Healthy, WearPercent = 12 } },
        };
        var screen = await AnalyzedAsync();
        Assert.True(screen.ReadMoreCommand.CanExecute(null));
        await screen.ReadMoreCommand.ExecuteAsync(null);

        Assert.IsType<ReadDeepDiagnosticsRequest>(Assert.Single(_services.LastRequests));
        Assert.Equal(NoticeKind.Success, screen.Notice!.Kind);
        Assert.Contains("71", screen.Facts.Single(f => f.Label == "Processeur").Hint, StringComparison.Ordinal);
        Assert.Equal("À surveiller", screen.Disks[0].HealthText); // un avertissement n'est jamais adouci
        Assert.Contains("12", screen.Disks[0].Measures, StringComparison.Ordinal);
        Assert.DoesNotContain("Température du processeur", screen.Unavailable);
        Assert.False(screen.CanOfferDeepRead);
    }

    [Theory]
    [InlineData(ElevatedStatus.Declined, NoticeKind.Information)]
    [InlineData(ElevatedStatus.Cancelled, NoticeKind.Information)]
    [InlineData(ElevatedStatus.Failed, NoticeKind.Warning)]
    public async Task Refus_ou_echec_administrateur_laisse_les_resultats_affiches(ElevatedStatus status, NoticeKind expected)
    {
        _services.ElevatedStatus = status;
        var screen = await AnalyzedAsync();
        await screen.ReadMoreCommand.ExecuteAsync(null);
        Assert.Equal(expected, screen.Notice!.Kind);
        Assert.True(screen.HasResult);
        Assert.True(screen.ReadMoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task Une_reponse_reussie_mais_vide_est_un_echec()
    {
        _services.Deep = null;
        var screen = await AnalyzedAsync();
        await screen.ReadMoreCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
        Assert.True(screen.CanOfferDeepRead);
    }

    [Fact]
    public async Task Exporte_sans_jamais_remplacer_un_fichier()
    {
        var path = Path.Join(_directory, "rapport.html");
        await File.WriteAllTextAsync(path, "existant");
        _services.SavePath = path;
        var screen = await AnalyzedAsync();
        await screen.ExportHtmlCommand.ExecuteAsync(null);

        var written = Path.Join(_directory, "rapport (2).html");
        Assert.Equal("existant", await File.ReadAllTextAsync(path));
        Assert.Equal("<!doctype html>", await File.ReadAllTextAsync(written));
        Assert.Contains("rapport (2).html", screen.Notice!.Text, StringComparison.Ordinal);
        screen.Notice.ActionCommand!.Execute(null);
        Assert.Equal([written], _services.Opened);
    }

    [Fact]
    public async Task Renoncer_a_l_export_ne_fait_rien()
    {
        var screen = await AnalyzedAsync();
        await screen.ExportJsonCommand.ExecuteAsync(null);
        Assert.Null(screen.Notice);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Un_export_impossible_est_explique()
    {
        _services.SavePath = Path.Join(_directory, "absent", "rapport.json");
        var screen = await AnalyzedAsync();
        await screen.ExportJsonCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
        Assert.Single(_services.Errors);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private async Task<DiagnosticViewModel> AnalyzedAsync()
    {
        var screen = Create();
        await screen.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(screen.HasResult);
        return screen;
    }

    private DiagnosticViewModel Create(OperationHost? operations = null) => new(
        new DiagnosticSession(_services, _services, _services, operations ?? new OperationHost(_services)),
        _services,
        _services,
        new ReportSaver(_services, _services, _services),
        _navigation);
}
