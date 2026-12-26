using System.IO;
using PcOptimizer.App.Services;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.History;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public sealed class HistoryViewModelTests : IDisposable
{
    private readonly FakeServices _services = new();
    private readonly FakeDialogs _dialogs;
    private readonly string _directory = Directory.CreateTempSubdirectory("pcopt-bilan-").FullName;

    public HistoryViewModelTests() => _dialogs = new FakeDialogs(_services);

    private FakeHistory History => _services.History;

    [Fact]
    public async Task Historique_vide()
    {
        var screen = await ActivatedAsync();
        Assert.True(screen.IsEmpty);
        Assert.Null(screen.PrimaryAction);
        Assert.Null(screen.ReadAlert);
    }

    [Fact]
    public async Task Historique_illisible_n_est_pas_presente_comme_vide()
    {
        History.LoadError = new IOException("verrou");
        var screen = await ActivatedAsync();
        Assert.False(screen.IsEmpty);
        Assert.False(screen.HasDays);
        Assert.Contains("n'a pas pu être lu", screen.ReadAlert!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Regroupe_par_jour_du_plus_recent_au_plus_ancien()
    {
        History.Entries.AddRange(FakeHistory.Samples);
        var screen = await ActivatedAsync();
        Assert.Equal(["Aujourd'hui", "Hier", "Lundi 9 mars 2026"], screen.Days.Select(d => d.Date));
        Assert.Equal([2, 2, 1], screen.Days.Select(d => d.Rows.Count));
    }

    [Fact]
    public async Task L_espace_libere_n_est_dit_qu_une_fois()
    {
        var sample = FakeHistory.Samples[0];
        History.Entries.AddRange([sample, sample with { Id = Guid.NewGuid(), Summary = "Nettoyage fait." }]);
        var rows = (await ActivatedAsync()).Days.SelectMany(d => d.Rows).ToList();
        Assert.Null(rows.Single(r => r.Summary.Contains("libérés", StringComparison.Ordinal)).Freed);
        Assert.Equal("4\u00A0Go libérés", rows.Single(r => r.Summary == "Nettoyage fait.").Freed);
    }

    [Fact]
    public async Task Annuler_n_est_propose_que_si_c_est_encore_possible()
    {
        History.Entries.AddRange(FakeHistory.Samples);
        var screen = await ActivatedAsync();
        Assert.Equal((true, null), Undo(screen, HistoryKind.StartupChange));
        Assert.Equal((false, "Définitif"), Undo(screen, HistoryKind.Cleanup));

        // Le déplacement n'est plus ouvert : ses originaux ont été supprimés.
        Assert.Equal((false, "Définitif"), Undo(screen, HistoryKind.Move));
        Assert.StartsWith("Annulé le", Undo(screen, HistoryKind.Hibernation).Text, StringComparison.Ordinal);

        _services.Moves.Jobs.Add(FakeMoves.Awaiting);
        await screen.ActivateAsync();
        Assert.Equal((true, null), Undo(screen, HistoryKind.Move));

        // Une action qui a échoué n'a rien à annuler, et n'est pas « définitive » non plus.
        Assert.Null(screen.Days[^1].Rows.Single().UndoneText);
    }

    [Fact]
    public async Task Annuler_passe_par_le_recapitulatif_puis_actualise()
    {
        History.Entries.AddRange(FakeHistory.Samples);
        var screen = await ActivatedAsync();
        var row = Row(screen, HistoryKind.StartupChange);
        _dialogs.Confirms = false;
        await screen.UndoCommand.ExecuteAsync(row);
        Assert.True(Row(screen, HistoryKind.StartupChange).CanUndo);

        _dialogs.Confirms = true;
        await screen.UndoCommand.ExecuteAsync(row);
        Assert.False(Row(screen, HistoryKind.StartupChange).CanUndo);
        Assert.StartsWith("Annuler : ", _dialogs.Shown[^1].Recap.Title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Le_bilan_couvre_toutes_les_actions()
    {
        History.Entries.AddRange(FakeHistory.Samples);
        _services.SavePath = Path.Join(_directory, "bilan.html");
        var screen = await ActivatedAsync();
        await screen.ExportCommand.ExecuteAsync(null);
        Assert.Equal(FakeHistory.Samples.Min(e => e.Date), History.ExportedSince);
        Assert.True(File.Exists(_services.SavePath));
        Assert.Equal(NoticeKind.Success, screen.Notice!.Kind);
        screen.Notice.DismissCommand!.Execute(null);
        Assert.Null(screen.Notice);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static HistoryRow Row(HistoryViewModel screen, HistoryKind kind) =>
        screen.Days.SelectMany(d => d.Rows).First(r => r.Entry.Kind == kind);

    private static (bool CanUndo, string? Text) Undo(HistoryViewModel screen, HistoryKind kind) =>
        (Row(screen, kind).CanUndo, Row(screen, kind).UndoneText);

    private async Task<HistoryViewModel> ActivatedAsync()
    {
        var screen = new HistoryViewModel(
            History, History, _services.Moves, History, new ReportSaver(_services, _services, _services), _dialogs, _services, new FixedTime());
        await screen.ActivateAsync();
        return screen;
    }
}
