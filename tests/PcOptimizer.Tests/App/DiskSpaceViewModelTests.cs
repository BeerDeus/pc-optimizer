using System.IO;
using System.Windows.Input;
using PcOptimizer.App.Controls;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class DiskSpaceViewModelTests
{
    private const long Go = 1024L * 1024 * 1024;

    private readonly FakeServices _services = new(FakePcs.SlowAndFull);
    private readonly FakeNavigation _navigation = new(ScreenId.DiskSpace, ScreenId.Move);
    private readonly MoveDraft _draft = new();
    private readonly AppSettingsService _settings;
    private readonly OperationHost _operations;

    public DiskSpaceViewModelTests()
    {
        _settings = new AppSettingsService(_services, _services);
        _operations = new OperationHost(_services);
    }

    [Fact]
    public async Task Fournit_l_espace_occupe_pour_un_avancement_reel()
    {
        var screen = Create();
        Assert.Equal("Analyser C:", screen.PrimaryAction!.Label);
        Assert.True(screen.ShowEmptyState);
        await screen.ScanCommand.ExecuteAsync(null);
        Assert.Equal((465 - 18) * Go, _services.LastScan!.VolumeUsedBytes);
        Assert.Equal(@"C:\", _services.LastScan.Root);
        Assert.True(screen.HasResult);
        Assert.Contains("Lecture seule", screen.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Espace_occupe_illisible_l_analyse_continue()
    {
        _services.StorageError = new IOException("refus");
        var screen = await ScannedAsync();
        Assert.Null(_services.LastScan!.VolumeUsedBytes);
        Assert.Null(screen.Gauge);
        Assert.NotEmpty(screen.Contents);
    }

    [Fact]
    public async Task L_ecart_avec_windows_est_montre()
    {
        var screen = await ScannedAsync();
        Assert.Contains("ne sont pas détaillés ici", screen.GapText, StringComparison.Ordinal);
        Assert.Contains(screen.Gauge!.Segments, s => s.Label == "Non détaillé");
        Assert.Equal(465 - 18, screen.Gauge.Segments.Sum(s => s.Bytes) / Go, 5d);
        Assert.Contains("seulement en ligne", screen.CloudText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Navigue_dans_les_dossiers_et_remonte()
    {
        var screen = await ScannedAsync();
        Assert.False(screen.GoUpCommand.CanExecute(null));
        var users = screen.Contents.Single(c => c.Name == "Utilisateurs").Folder;
        screen.OpenFolderCommand.Execute(users);
        screen.OpenFolderCommand.Execute(users!.Children[0]);
        Assert.Equal(["Disque C:", "Utilisateurs", "Camille"], screen.Crumbs.Select(c => c.Name));
        Assert.True(screen.Crumbs[^1].IsLast);
        screen.GoUpCommand.Execute(null);
        Assert.Same(users, screen.CurrentFolder);
        Assert.Null(screen.Choice);
    }

    [Fact]
    public async Task La_liste_equivaut_a_la_carte()
    {
        var screen = await ScannedAsync();
        screen.ToggleViewCommand.Execute(null);
        Assert.False(screen.ShowsMap);
        Assert.Equal(screen.CurrentFolder!.Children.Count + 1, screen.Contents.Count); // + les fichiers directs
        Assert.Equal("Utilisateurs", screen.Contents[0].Name);
        screen.SelectedContent = screen.Contents[0];
        Assert.True(screen.OpenChoiceCommand.CanExecute(null));
        Assert.Equal(@"C:\Users", screen.Choice!.Path);
    }

    [Fact]
    public async Task Rien_de_windows_n_est_propose_au_deplacement()
    {
        var screen = await ScannedAsync();
        screen.SelectedContent = screen.Contents.Single(c => c.Name == "Windows");
        Assert.False(screen.MoveChoiceCommand.CanExecute(null));
        Assert.NotNull(screen.Choice!.Advice);
        foreach (var name in new[] { "Utilisateurs", "Programmes (x86)" })
        {
            screen.SelectedContent = screen.Contents.Single(c => c.Name == name);
            Assert.False(screen.MoveChoiceCommand.CanExecute(null), name);
        }

        var session = screen.Contents[0].Folder!.Children[0];
        screen.OpenFolderCommand.Execute(session);
        screen.SelectedContent = screen.Contents.Single(c => c.Name == "Vidéos");
        Assert.True(screen.MoveChoiceCommand.CanExecute(null));
        Assert.Equal(@"C:\Users\Camille\Videos", screen.Choice!.Path);

        Assert.DoesNotContain(screen.LargeFiles, f => f.Name == "pagefile.sys");
        screen.IncludeSystem = true;
        await Wait.UntilAsync(() => screen.LargeFiles.Any(f => f.Name == "pagefile.sys"));
        Assert.False(screen.LargeFiles.Single(f => f.Name == "pagefile.sys").CanMove);
    }

    [Fact]
    public async Task Deplacer_preremplit_l_autre_ecran_sans_rien_lancer()
    {
        var screen = await ScannedAsync();
        screen.SelectedRow = screen.LargeFiles.First(f => f.CanMove);
        screen.MoveRowCommand.Execute(null);
        Assert.Equal(ScreenId.Move, _navigation.Current);
        Assert.Equal(screen.SelectedRow.Path, _draft.Take()!.SourcePath);
        Assert.Null(_draft.Take());
    }

    [Fact]
    public async Task Les_seuils_des_parametres_s_appliquent_au_retour_sur_l_ecran()
    {
        var screen = await ScannedAsync();
        Assert.Contains("100", screen.LargeFilesTitle, StringComparison.Ordinal);
        Assert.Contains(screen.OldFiles, f => f.Name.StartsWith("Vacances", StringComparison.Ordinal));

        _settings.Update(s => s with { LargeFileMegabytes = 8192, OldFileMonths = 120 });
        await screen.ActivateAsync();
        Assert.All(screen.LargeFiles, f => Assert.Contains("Go", f.Size, StringComparison.Ordinal));
        Assert.Equal(2, screen.LargeFiles.Count);
        Assert.Empty(screen.OldFiles);
        Assert.Contains("10 ans", screen.OldFilesTitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Les_doublons_sont_en_consultation_seule()
    {
        var screen = Create();
        Assert.False(screen.FindDuplicatesCommand.CanExecute(null));
        await screen.ScanCommand.ExecuteAsync(null);
        await screen.FindDuplicatesCommand.ExecuteAsync(null);
        Assert.Equal(2, screen.Duplicates.Count);
        Assert.StartsWith("2 exemplaires", screen.Duplicates[0].Title, StringComparison.Ordinal);
        Assert.All(screen.Duplicates.SelectMany(d => d.Files), f => Assert.False(f.CanMove));

        _services.Duplicates = [];
        await screen.FindDuplicatesCommand.ExecuteAsync(null);
        Assert.Contains("Aucun doublon", screen.DuplicatesSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Annulation_et_erreur_sont_expliquees()
    {
        _services.ScanGate = new TaskCompletionSource();
        var screen = Create();
        var run = screen.ScanCommand.ExecuteAsync(null);
        Assert.Null(screen.PrimaryAction);
        _operations.CancelCommand.Execute(null);
        await run;
        Assert.Equal(NoticeKind.Information, screen.Notice!.Kind);
        Assert.False(screen.HasResult);

        _services.ScanGate = null;
        _services.ScanError = new IOException("disque");
        await screen.ScanCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
    }

    [Fact]
    public async Task Un_element_disparu_est_signale()
    {
        var screen = await ScannedAsync();
        _services.ExplorerWorks = false;
        await screen.ShowFileCommand.ExecuteAsync(screen.LargeFiles[0]);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
    }

    [Fact]
    public void Les_fleches_choisissent_la_tuile_voisine()
    {
        var tiles = TreemapLayout.Compute(FakeScans.FullDisk.Root, 1000, 400).Where(t => t.Depth == 0).ToList();
        var first = Treemap.Neighbor(tiles, null, Key.Right)!;
        Assert.Same(tiles[0], first);

        // Depuis la première tuile, les flèches atteignent toutes les autres.
        var reached = new HashSet<TreemapTile> { first };
        var queue = new Queue<TreemapTile>([first]);
        while (queue.TryDequeue(out var tile))
        {
            foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down })
            {
                if (Treemap.Neighbor(tiles, tile, key) is { } next && reached.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        Assert.Equal(tiles.Count, reached.Count);
    }

    private async Task<DiskSpaceViewModel> ScannedAsync()
    {
        var screen = Create();
        await screen.ScanCommand.ExecuteAsync(null);
        Assert.True(screen.HasResult);
        return screen;
    }

    private DiskSpaceViewModel Create()
    {
        var advisor = new FileAdvisor(_services);
        return new DiskSpaceViewModel(
            _services, _services, new ScanQueries(advisor), advisor, _services, _services, _settings, _operations, _navigation, _draft, _services, FakePcs.Locations,
            new FixedTime());
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 14, 9, 0, 0, TimeSpan.Zero);
    }
}
