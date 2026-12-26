using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Safety;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.App.ViewModels;

public sealed record Crumb(FolderNode Folder, string Name, bool IsLast);

/// <param name="Folder"><c>null</c> = fichiers directs du dossier affiché.</param>
public sealed record ContentRow(FolderNode? Folder, string Name, string Size, string Share, string? Advice)
{
    public bool CanOpen => Folder is { Children.Count: > 0 };

    public string AccessibleName => $"{Name}, {Size}, {Share} de ce dossier" + (Advice is null ? string.Empty : $", {Advice}");
}

/// <summary>Ligne des listes Dossiers, Gros fichiers et Fichiers anciens.</summary>
public sealed record PathRow(string Path, string Name, string Location, string Size, string? Date, string? Advice, bool CanMove, bool IsFolder = false)
{
    /// <summary>Tout ce que montre la ligne, pour un lecteur d'écran.</summary>
    public string AccessibleName => string.Join(", ", new[] { Name, Size, Date is null ? null : $"modifié le {Date}", $"dans {Location}", Advice }.OfType<string>());
}

public sealed record DuplicateRow(string Title, string Wasted, IReadOnlyList<PathRow> Files)
{
    public string AccessibleName => $"{Title}, {Wasted}";
}

/// <summary>Élément choisi dans la carte ou dans la liste équivalente.</summary>
public sealed record FolderChoice(FolderNode? Folder, string Path, string Name, string Summary, string? Advice, bool CanOpen, bool CanMove);

public sealed partial class DiskSpaceViewModel : ScreenViewModel
{
    private const int MaxRows = 200;

    /// <summary>Un écart plus petit n'a rien d'utile à montrer dans la jauge.</summary>
    private const double MinSegmentShare = 0.01;

    private readonly IDiskScanner _scanner;
    private readonly IDuplicateFinder _duplicates;
    private readonly ScanQueries _queries;
    private readonly FileAdvisor _advisor;
    private readonly IStorageInventory _storage;
    private readonly IShellOpener _opener;
    private readonly AppSettingsService _settings;
    private readonly OperationHost _operations;
    private readonly INavigationService _navigation;
    private readonly MoveDraft _moveDraft;
    private readonly ILocalLog _log;
    private readonly TimeProvider _time;
    private readonly SystemLocations _locations;
    private readonly string _root;
    private ScanResult? _result;
    private int _listVersion;

    public DiskSpaceViewModel(
        IDiskScanner scanner,
        IDuplicateFinder duplicates,
        ScanQueries queries,
        FileAdvisor advisor,
        IStorageInventory storage,
        IShellOpener opener,
        AppSettingsService settings,
        OperationHost operations,
        INavigationService navigation,
        MoveDraft moveDraft,
        ILocalLog log,
        SystemLocations locations,
        TimeProvider? time = null)
    {
        _scanner = scanner;
        _duplicates = duplicates;
        _queries = queries;
        _advisor = advisor;
        _storage = storage;
        _opener = opener;
        _settings = settings;
        _operations = operations;
        _navigation = navigation;
        _moveDraft = moveDraft;
        _log = log;
        _locations = locations;
        _root = locations.SystemDrive;
        _time = time ?? TimeProvider.System;
        operations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationHost.IsRunning))
            {
                UpdateState();
            }
        };
        UpdateState();
    }

    public override string Title => "Espace disque";

    /// <summary>La mention « Lecture seule » reste visible dans tous les états.</summary>
    public override string Description => $"Ce qui prend de la place sur {Drive}, en lecture seule : rien n'est modifié.";

    public string FoldersHelp => "Les tailles ne s'additionnent pas : un dossier comprend tout ce qu'il contient, sous-dossiers compris.";

    public string OldFilesHelp => ScanTexts.OldFilesHelp;

    public string DuplicatesWarning => ScanTexts.DuplicatesWarning;

    private string Drive => _root.TrimEnd('\\');

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyCanExecuteChangedFor(nameof(FindDuplicatesCommand))]
    public partial bool HasResult { get; private set; }

    public bool ShowEmptyState => !HasResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindDuplicatesCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string EmptyTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial GaugeModel? Gauge { get; private set; }

    /// <summary>Ce que l'analyse n'a pas pu détailler, dit franchement.</summary>
    [ObservableProperty]
    public partial string? GapText { get; private set; }

    [ObservableProperty]
    public partial string? CloudText { get; private set; }

    [ObservableProperty]
    public partial FolderNode? CurrentFolder { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<Crumb> Crumbs { get; private set; } = [];

    /// <summary>Même contenu que la carte, en liste : pour le clavier, les lecteurs d'écran, ou par goût.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMap))]
    [NotifyPropertyChangedFor(nameof(ViewToggleLabel))]
    public partial bool ShowsList { get; private set; }

    public bool ShowsMap => !ShowsList;

    public string ViewToggleLabel => ShowsList ? "Afficher la carte" : "Afficher en liste";

    [ObservableProperty]
    public partial IReadOnlyList<ContentRow> Contents { get; private set; } = [];

    [ObservableProperty]
    public partial TreemapTile? SelectedTile { get; set; }

    [ObservableProperty]
    public partial ContentRow? SelectedContent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoice))]
    [NotifyPropertyChangedFor(nameof(CanMoveChoice))]
    [NotifyPropertyChangedFor(nameof(MoveChoiceHint))]
    [NotifyCanExecuteChangedFor(nameof(OpenChoiceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowChoiceCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveChoiceCommand))]
    public partial FolderChoice? Choice { get; private set; }

    public bool HasChoice => Choice is not null;

    public bool CanMoveChoice => Choice?.CanMove == true;

    /// <summary>Dit pourquoi « Déplacer… » n'est pas proposé, au lieu de le griser sans explication.</summary>
    public string? MoveChoiceHint => Choice is null ? null : DescribeMove(Choice.CanMove, Choice.Advice);

    public string? MoveRowHint => SelectedRow is null ? null : DescribeMove(SelectedRow.CanMove, SelectedRow.Advice);

    public bool CanMoveSelectedRow => SelectedRow?.CanMove == true;

    /// <summary>Montrer aussi ce qui appartient à Windows, utile pour comprendre mais jamais à supprimer.</summary>
    [ObservableProperty]
    public partial bool IncludeSystem { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<PathRow> Folders { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PathRow> LargeFiles { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<PathRow> OldFiles { get; private set; } = [];

    [ObservableProperty]
    public partial string LargeFilesTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string OldFilesTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowRowCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveRowCommand))]
    [NotifyPropertyChangedFor(nameof(MoveRowHint))]
    [NotifyPropertyChangedFor(nameof(CanMoveSelectedRow))]
    public partial PathRow? SelectedRow { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DuplicateRow> Duplicates { get; private set; } = [];

    /// <summary><c>null</c> tant que la recherche n'a pas été faite.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindDuplicatesLabel))]
    public partial string? DuplicatesSummary { get; private set; }

    public string FindDuplicatesLabel => DuplicatesSummary is null ? "Chercher les doublons" : "Chercher à nouveau";

    [RelayCommand]
    private async Task ScanAsync()
    {
        Notice = null;
        ScanResult? scanned = null;
        VolumeInfo? volume = null;
        var outcome = await _operations.RunAsync($"Analyse de {Drive}", async (progress, token) =>
        {
            volume = await ReadVolumeAsync(token);
            var options = new ScanOptions
            {
                Root = _root,
                VolumeUsedBytes = volume is { TotalBytes: { } total, FreeBytes: { } free } ? Math.Max(0, total - free) : null,
            };
            var relay = new ProgressRelay<ScanProgress, OperationProgress>(progress, p => new OperationProgress(
                p.Fraction,
                $"Lecture du disque {Drive}",
                $"{Format.Count(p.FilesSeen)} fichiers, {Format.Size(p.BytesSeen)}"));
            scanned = await _scanner.ScanAsync(options, relay, token);
        });
        switch (outcome.Status)
        {
            case OperationStatus.Completed when scanned is not null:
                await ShowResultAsync(scanned, volume);
                break;
            case OperationStatus.Cancelled:
                ShowNotice(NoticeKind.Information, HasResult
                    ? "Analyse annulée. Les résultats affichés sont ceux de l'analyse précédente."
                    : "Analyse annulée. Rien n'a été modifié.");
                break;
            case OperationStatus.Failed:
                ShowNotice(NoticeKind.Warning, $"Le disque {Drive} n'a pas pu être analysé. Rien n'a été modifié : vous pouvez réessayer.");
                break;
            default:
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanFindDuplicates))]
    private async Task FindDuplicatesAsync()
    {
        if (_result is not { } result)
        {
            return;
        }

        Notice = null;
        IReadOnlyList<DuplicateGroup> groups = [];
        var outcome = await _operations.RunAsync("Recherche de doublons", async (progress, token) =>
            groups = await _duplicates.FindAsync(result.Files, progress, token));
        if (outcome.Status == OperationStatus.Cancelled)
        {
            ShowNotice(NoticeKind.Information, "Recherche annulée. Rien n'a été modifié.");
        }
        else if (outcome.Status == OperationStatus.Failed)
        {
            ShowNotice(NoticeKind.Warning, "La recherche de doublons s'est arrêtée à cause d'une erreur. Rien n'a été modifié.");
        }
        else if (outcome.Status == OperationStatus.Completed && _result == result)
        {
            ShowDuplicates(groups);
        }
    }

    private bool CanFindDuplicates() => HasResult && !IsBusy;

    [RelayCommand]
    private void ToggleView()
    {
        ShowsList = !ShowsList;
        SelectedTile = null;
        SelectedContent = null;
        Choice = null;
    }

    [RelayCommand]
    private void OpenFolder(FolderNode? folder)
    {
        if (folder is { Children.Count: > 0 })
        {
            ShowFolder(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp() => ShowFolder(CurrentFolder!.Parent!);

    private bool CanGoUp() => CurrentFolder?.Parent is not null;

    [RelayCommand(CanExecute = nameof(CanOpenChoice))]
    private void OpenChoice() => OpenFolder(Choice!.Folder);

    private bool CanOpenChoice() => Choice?.CanOpen == true;

    [RelayCommand(CanExecute = nameof(HasChoice))]
    private Task ShowChoiceAsync() => ShowInExplorerAsync(Choice!.Path);

    [RelayCommand(CanExecute = nameof(CanMoveChoice))]
    private void MoveChoice() => ProposeMove(Choice!.Path, isFolder: true);

    [RelayCommand(CanExecute = nameof(HasSelectedRow))]
    private Task ShowRowAsync() => ShowInExplorerAsync(SelectedRow!.Path);

    private bool HasSelectedRow() => SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanMoveRow))]
    private void MoveRow() => ProposeMove(SelectedRow!.Path, SelectedRow.IsFolder);

    private bool CanMoveRow() => SelectedRow?.CanMove == true;

    [RelayCommand]
    private Task ShowFileAsync(PathRow? row) => row is null ? Task.CompletedTask : ShowInExplorerAsync(row.Path);

    partial void OnSelectedTileChanged(TreemapTile? value) => Choice = value switch
    {
        null => null,
        { IsOthers: true } => Describe(value.Folder, $"{ScanTexts.OthersTile}, dans {FolderNames.Display(value.Folder)}", value.SizeOnDisk, isWholeFolder: false),
        { IsOwnFiles: true } => Describe(value.Folder, $"{ScanTexts.OwnFilesTile} ({FolderNames.Display(value.Folder)})", value.SizeOnDisk, isWholeFolder: false),
        _ => Describe(value.Folder, FolderNames.Display(value.Folder), value.SizeOnDisk, isWholeFolder: true),
    };

    partial void OnSelectedContentChanged(ContentRow? value) => Choice = value switch
    {
        null => null,
        { Folder: { } folder } => Describe(folder, FolderNames.Display(folder), folder.SizeOnDisk, isWholeFolder: true),
        _ => Describe(CurrentFolder!, ScanTexts.OwnFilesTile, CurrentFolder!.OwnFilesSize, isWholeFolder: false),
    };

    partial void OnIncludeSystemChanged(bool value) => _ = RefreshListsAsync();

    /// <summary>Les seuils ont pu changer dans les Paramètres.</summary>
    public override Task ActivateAsync() => RefreshListsAsync();

    private async Task<VolumeInfo?> ReadVolumeAsync(CancellationToken token)
    {
        try
        {
            return (await _storage.ReadAsync(token)).FindVolume(_root);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Sans l'espace occupé, l'avancement devient indéterminé mais l'analyse reste possible.
            _log.Error("Lecture de l'espace occupé", e);
            return null;
        }
    }

    private async Task ShowResultAsync(ScanResult result, VolumeInfo? volume)
    {
        _result = result;
        Duplicates = [];
        DuplicatesSummary = null;
        SelectedRow = null;
        Gauge = BuildGauge(result, volume);
        GapText = DescribeGap(result);
        CloudText = result.CloudOnlyLogicalBytes > 0
            ? $"{Format.Size(result.CloudOnlyLogicalBytes)} de fichiers OneDrive sont seulement en ligne : ils n'occupent pas ce disque et n'ont pas été ouverts."
            : null;
        ShowFolder(result.Root);
        await RefreshListsAsync();
        HasResult = true;
        UpdateState();
    }

    private void ShowFolder(FolderNode folder)
    {
        CurrentFolder = folder;
        SelectedTile = null;
        SelectedContent = null;
        Choice = null;
        GoUpCommand.NotifyCanExecuteChanged();

        var chain = new List<Crumb>();
        for (var node = folder; node is not null; node = node.Parent)
        {
            chain.Add(new Crumb(node, FolderNames.Display(node), node == folder));
        }

        chain.Reverse();
        Crumbs = chain;

        var rows = folder.Children
            .Where(c => c.SizeOnDisk > 0)
            .Select(c => (Size: c.SizeOnDisk, Row: new ContentRow(c, FolderNames.Display(c), Format.Size(c.SizeOnDisk), ShareOf(c.SizeOnDisk, folder), AdviceFor(c))))
            .ToList();
        if (folder.OwnFilesSize > 0)
        {
            rows.Add((folder.OwnFilesSize, new ContentRow(null, ScanTexts.OwnFilesTile, Format.Size(folder.OwnFilesSize), ShareOf(folder.OwnFilesSize, folder), null)));
        }

        Contents = [.. rows.OrderByDescending(r => r.Size).Select(r => r.Row)];
    }

    /// <summary>Tris sur des centaines de milliers d'éléments : hors du thread de l'interface.</summary>
    private async Task RefreshListsAsync()
    {
        if (_result is not { } result)
        {
            return;
        }

        var version = ++_listVersion;
        var includeSystem = IncludeSystem;
        var settings = _settings.Current;
        var now = _time.GetUtcNow();
        var oldAge = now - now.AddMonths(-settings.OldFileMonths);
        var minimum = settings.LargeFileMegabytes * 1024L * 1024;
        var canMove = _navigation.CanNavigate(ScreenId.Move);
        var (folders, large, old) = await Task.Run(() => (
            _queries.LargestFolders(result.Root, MaxRows, includeSystem)
                .Select(f => Row(f.Path, f.Folder.SizeOnDisk, null, f.Advice, canMove) with { Name = FolderNames.Display(f.Folder), IsFolder = true }).ToList(),
            _queries.LargestFiles(result.Files.Where(f => f.SizeOnDisk >= minimum), MaxRows, includeSystem)
                .Select(f => Row(f.File.Path, f.File.SizeOnDisk, f.File.LastWrite, f.Advice, canMove)).ToList(),
            _queries.OldFiles(result.Files, oldAge, now, MaxRows, includeSystem)
                .Select(f => Row(f.File.Path, f.File.SizeOnDisk, f.File.LastWrite, f.Advice, canMove)).ToList()));
        if (version != _listVersion)
        {
            return;
        }

        Folders = folders;
        LargeFiles = large;
        OldFiles = old;
        LargeFilesTitle = $"Fichiers de plus de {Format.Size(minimum)}{Limited(large.Count)}";
        OldFilesTitle = $"Fichiers non modifiés depuis {SettingsViewModel.MonthsLabel(settings.OldFileMonths)}{Limited(old.Count)}";
    }

    private void ShowDuplicates(IReadOnlyList<DuplicateGroup> groups)
    {
        Duplicates =
        [
            .. groups.OrderByDescending(g => g.WastedBytes).Take(MaxRows).Select(g => new DuplicateRow(
                $"{Format.Count(g.Files.Count)} exemplaires de {Format.Size(g.FileSize)}",
                $"{Format.Size(g.WastedBytes)} en double",
                [.. g.Files.Select(f => Row(f.Path, f.SizeOnDisk, f.LastWrite, FileAdvice.None, canMove: false))])),
        ];
        DuplicatesSummary = groups.Count == 0
            ? "Aucun doublon trouvé parmi vos fichiers de plus de 1 Mo."
            : $"{DiagnosticTexts.Plural(groups.Count, "groupe", "groupes")} de fichiers identiques, "
              + $"{Format.Size(groups.Sum(g => g.WastedBytes))} en double au total{Limited(groups.Count)}.";
    }

    private void UpdateState()
    {
        IsBusy = _operations.IsRunning;
        PrimaryAction = IsBusy
            ? null
            : new PrimaryAction(HasResult ? "Analyser à nouveau" : $"Analyser {Drive}", ScanCommand, HasResult ? "Refresh" : "Analyze");
        EmptyTitle = IsBusy ? "Analyse en cours" : $"Le disque {Drive} n'a pas encore été analysé";
        EmptyText = IsBusy
            ? "La carte du disque s'affichera ici. Vous pouvez changer d'écran : l'analyse continue."
            : "L'analyse mesure chaque dossier, puis dessine une carte : plus un dossier est gros, plus sa case est grande. "
              + "Elle prend en général une à quelques minutes. Aucun fichier n'est ouvert ni modifié.";
    }

    private FolderChoice Describe(FolderNode folder, string name, long size, bool isWholeFolder)
    {
        var path = folder.FullPath;
        var advice = isWholeFolder ? _advisor.Advise(path, isFolder: true) : FileAdvice.None;
        return new FolderChoice(
            isWholeFolder ? folder : null,
            path,
            name,
            $"{Format.Size(size)}, soit {ShareOf(size, _result!.Root)} de tout ce qui a été analysé sur {Drive}",
            advice.Text,
            isWholeFolder && folder.Children.Count > 0 && folder != CurrentFolder,
            isWholeFolder && CanSuggestMove(path, advice) && _navigation.CanNavigate(ScreenId.Move));
    }

    private string? AdviceFor(FolderNode folder) => _advisor.Advise(folder.FullPath, isFolder: true).Text;

    private string? DescribeMove(bool canMove, string? advice) =>
        canMove || !_navigation.CanNavigate(ScreenId.Move) ? null
        : advice is not null ? "Ne peut pas être déplacé d'ici : cet élément sert à Windows ou à un programme."
        : "Ne peut pas être déplacé d'un bloc : choisissez plutôt un de ses sous-dossiers.";

    private static string ShareOf(long size, FolderNode folder)
    {
        if (folder.SizeOnDisk <= 0)
        {
            return "0\u00A0%";
        }

        var share = (double)size / folder.SizeOnDisk;
        return share < 0.01 ? "moins de 1\u00A0%" : Format.Percent(share);
    }

    private static string Limited(int count) => count >= MaxRows ? $" (les {MaxRows} plus gros)" : string.Empty;

    /// <summary>
    /// Évite de proposer ce qui sera refusé : ce qui appartient à Windows ou à un programme, et les dossiers qui contiennent la session.
    /// Le contrôle qui fait foi reste celui de la simulation du déplacement.
    /// </summary>
    private bool CanSuggestMove(string path, FileAdvice advice) =>
        advice.Text is null && !WindowsPath.IsSameOrUnder(_locations.UserProfile, path);

    private PathRow Row(string path, long size, DateTimeOffset? date, FileAdvice advice, bool canMove)
    {
        // Path.GetFileName ne coupe pas « C:\ » sous Linux : la séparation Windows est explicite.
        var cut = path.TrimEnd('\\').LastIndexOf('\\');
        return new PathRow(
            path,
            cut < 0 ? path : path[(cut + 1)..],
            cut < 0 ? string.Empty : path[..Math.Max(cut, 2)] + (cut == 2 ? "\\" : string.Empty),
            Format.Size(size),
            date is null ? null : Format.Date(date),
            advice.Text,
            canMove && CanSuggestMove(path, advice));
    }

    private static GaugeModel? BuildGauge(ScanResult result, VolumeInfo? volume)
    {
        if (volume is null)
        {
            return null;
        }

        var gauge = GaugeModel.FromVolume(volume);
        if (!gauge.IsKnown)
        {
            return gauge;
        }

        long SizeOf(DiskUsage usage) => result.Root.Children.Where(c => DiskUsage.Of(c) == usage).Sum(c => c.SizeOnDisk);
        var gap = gauge.TotalBytes!.Value - gauge.FreeBytes!.Value - result.TotalSizeOnDisk;
        GaugeSegment[] segments =
        [
            Segment(DiskUsage.Users, SizeOf(DiskUsage.Users)),
            Segment(DiskUsage.Programs, SizeOf(DiskUsage.Programs)),
            Segment(DiskUsage.Windows, SizeOf(DiskUsage.Windows)),
            Segment(DiskUsage.Others, SizeOf(DiskUsage.Others) + result.Root.OwnFilesSize),
            Segment(DiskUsage.Unread, gap),
        ];
        return gauge with { Segments = [.. segments.Where(s => s.Bytes > gauge.TotalBytes * MinSegmentShare)] };

        static GaugeSegment Segment(DiskUsage usage, long bytes) => new(usage.Label, bytes, usage.Tone);
    }

    /// <summary>Écart avec l'espace occupé selon Windows, en mots simples.</summary>
    private static string? DescribeGap(ScanResult result)
    {
        if (result.VolumeUsedBytes is not { } used)
        {
            return null;
        }

        var gap = used - result.TotalSizeOnDisk;
        if (gap < 0)
        {
            return ScanTexts.DescribeGap(result);
        }

        var unread = result.DeniedFolders + result.UnreadableFolders;
        return $"{Format.Size(gap)} ne sont pas détaillés : "
            + (unread > 0 ? $"Windows ne laisse pas lire {DiagnosticTexts.Plural(unread, "dossier", "dossiers")}, et il garde " : "Windows garde ")
            + "aussi de la place pour ses points de restauration et son propre fonctionnement.";
    }

    private async Task ShowInExplorerAsync(string path)
    {
        try
        {
            if (await _opener.ShowInExplorer(path))
            {
                return;
            }
        }
        catch (Exception e)
        {
            _log.Error("Ouverture de l'Explorateur", e);
        }

        ShowNotice(NoticeKind.Warning, "L'Explorateur n'a pas pu montrer cet élément. Il a peut-être été déplacé ou supprimé depuis l'analyse.");
    }

    private void ProposeMove(string path, bool isFolder)
    {
        _moveDraft.Propose(path, isFolder);
        _navigation.Navigate(ScreenId.Move);
    }
}
