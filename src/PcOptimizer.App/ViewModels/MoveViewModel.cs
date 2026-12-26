using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.App.ViewModels;

/// <summary>Déplacement non terminé, avec les seules actions possibles dans son état.</summary>
public sealed record MoveJobRow(
    MoveJob Job, string Name, string StateText, string Explanation, string From, string To, BadgeTone Tone, bool CanFinalize, string ResumeLabel)
{
    public bool CanResume => Job is { CanResume: true, Problem: null };

    public bool CanRollBack => Job is { CanRollBack: true, Problem: null };

    /// <summary>Ni la suite ni le retour ne sont possibles : il ne reste qu'à retirer la ligne, sans toucher aux fichiers.</summary>
    public bool CanClose => Job.CanClose;

    /// <summary>Un journal illisible ne dit pas où est la copie.</summary>
    public bool CanShow => To.Contains('\\', StringComparison.Ordinal);

    public IReadOnlyList<ActionIssue> KeptFiles => Job.KeptFiles;

    public static MoveJobRow Create(MoveJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var source = job.Plan.SourcePath;
        var cut = source.TrimEnd('\\').LastIndexOf('\\');
        var name = job.Plan.Request.KnownFolder is { } known ? NameOf(known)
            : cut >= 0 ? source.TrimEnd('\\')[(cut + 1)..]
            : job.Problem is not null ? "Déplacement illisible"
            : source;
        var (state, explanation, tone) = Describe(job);
        return new MoveJobRow(
            job,
            name,
            state,
            explanation,
            source,
            job.CurrentDestinationPath ?? job.Plan.DestinationPath,
            tone,
            job is { Stage: MoveStage.AwaitingConfirmation, Problem: null },
            job.Stage switch
            {
                MoveStage.DeletingOriginals => "Reprendre la suppression des originaux",
                MoveStage.RollingBack => "Terminer le retour en arrière",
                _ => "Reprendre la copie",
            });
    }

    private static string NameOf(KnownFolderId folder) => folder switch
    {
        KnownFolderId.Desktop => "Bureau",
        KnownFolderId.Downloads => "Téléchargements",
        KnownFolderId.Music => "Musique",
        KnownFolderId.Pictures => "Images",
        KnownFolderId.Videos => "Vidéos",
        _ => "Documents",
    };

    private static (string State, string Explanation, BadgeTone Tone) Describe(MoveJob job) => (job.Problem, job.Stage) switch
    {
        ({ } problem, _) => ("À vérifier", problem, BadgeTone.Danger),
        (_, MoveStage.AwaitingConfirmation) => (
            "Tout est là ?",
            "La copie est vérifiée. Les originaux existent encore : la place n'est pas libérée. "
            + "Ouvrez quelques fichiers au nouvel emplacement, puis confirmez.",
            BadgeTone.Information),
        (_, MoveStage.DeletingOriginals) => (
            "Interrompu",
            "La suppression des originaux s'est arrêtée en route. Chaque fichier supprimé a sa copie vérifiée : vous pouvez reprendre.",
            BadgeTone.Attention),
        (_, MoveStage.RollingBack) => (
            "Interrompu",
            "Le retour à l'ancien emplacement s'est arrêté en route. Il reste à remettre l'ancien emplacement en service ou à retirer la copie : vous pouvez reprendre.",
            BadgeTone.Attention),
        (_, MoveStage.Closing) => (
            "Interrompu",
            "Le retrait de la liste s'est arrêté en route. Aucun fichier n'a été supprimé : vous pouvez reprendre.",
            BadgeTone.Attention),
        _ => (
            "Interrompu",
            $"La copie s'est arrêtée après {Format.Size(job.CopiedBytes)} sur {Format.Size(job.Plan.TotalBytes)}. PC Optimizer n'a pas touché à vos fichiers d'origine.",
            BadgeTone.Attention),
    };
}

public sealed record KnownFolderRow(KnownFolder Folder, string? Note)
{
    public bool CanChoose => Folder.BlockedReason is null;

    public string AccessibleName => Note is null ? $"{Folder.DisplayName}, {Folder.CurrentPath}" : $"{Folder.DisplayName}, {Folder.CurrentPath}, {Note}";
}

public sealed record NoticeLine(string Text, bool IsBlocking);

public sealed record MoveTargetRow(MoveTarget Target, string Name, string Space, string Kind, IReadOnlyList<NoticeLine> Notices)
{
    public bool CanChoose => !Target.IsBlocked;

    public string AccessibleName => string.Join(", ", Notices.Select(n => n.Text).Prepend(Space).Prepend(Name));
}

public sealed record GameRow(string Name, string Size, string Launcher, string Location, bool IsOnSystemDrive);

public sealed record GameGuide(string Sentence, IReadOnlyList<string> Steps, IReadOnlyList<GameRow> Games);

/// <summary>Ce que l'utilisateur veut déplacer.</summary>
public sealed record MoveSource(string Path, string Name, bool IsFolder, KnownFolderId? KnownFolder);

public sealed partial class MoveViewModel : ScreenViewModel
{
    /// <summary>Vrai aussi pendant une fermeture : le journal du déplacement permet de reprendre exactement où il en était.</summary>
    private const string SafeToInterruptDeletion =
        "Vous pouvez fermer sans rien perdre : chaque original n'est supprimé qu'après relecture de sa copie. "
        + "PC Optimizer vous proposera de reprendre à la prochaine ouverture.";

    private const string SafeToInterrupt =
        "Vous pouvez fermer sans rien perdre : le déplacement s'arrêtera, vos fichiers d'origine resteront en place, "
        + "et PC Optimizer vous proposera de le reprendre à la prochaine ouverture.";

    private readonly IMoveService _moves;
    private readonly IGameDetector _games;
    private readonly IStorageInventory _storage;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _pickers;
    private readonly IShellOpener _opener;
    private readonly OperationHost _operations;
    private readonly MoveDraft _draft;
    private readonly ILocalLog _log;
    private bool _gamesRead;
    private int _targetsVersion;

    public MoveViewModel(
        IMoveService moves,
        IGameDetector games,
        IStorageInventory storage,
        IDialogService dialogs,
        IFileDialogs pickers,
        IShellOpener opener,
        OperationHost operations,
        MoveDraft draft,
        ILocalLog log)
    {
        _moves = moves;
        _games = games;
        _storage = storage;
        _dialogs = dialogs;
        _pickers = pickers;
        _opener = opener;
        _operations = operations;
        _draft = draft;
        _log = log;
        operations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationHost.IsRunning))
            {
                UpdateState();
            }
        };
        UpdateState();
    }

    public override string Title => "Déplacement";

    public override string Description =>
        "Déplacez des fichiers vers un autre disque. Ils sont copiés, relus et comparés ; les originaux restent jusqu'à votre confirmation.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    [NotifyCanExecuteChangedFor(nameof(FinalizeCommand))]
    [NotifyCanExecuteChangedFor(nameof(RollBackCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenJobs))]
    public partial IReadOnlyList<MoveJobRow> OpenJobs { get; private set; } = [];

    public bool HasOpenJobs => OpenJobs.Count > 0;

    /// <summary>Sans la liste des déplacements ouverts, un nouveau pourrait se marcher dessus : on le dit.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? JobsAlert { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<KnownFolderRow> KnownFolders { get; private set; } = [];

    [ObservableProperty]
    public partial KnownFolderRow? SelectedKnownFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    [NotifyPropertyChangedFor(nameof(CanLeaveLink))]
    [NotifyPropertyChangedFor(nameof(CustomSource))]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    public partial MoveSource? Source { get; private set; }

    public bool HasSource => Source is not null;

    /// <summary>Emplacement choisi à la main, affiché sous les dossiers Windows.</summary>
    public string? CustomSource => Source is { KnownFolder: null } source ? source.Path : null;

    [ObservableProperty]
    public partial IReadOnlyList<MoveTargetRow> Targets { get; private set; } = [];

    [ObservableProperty]
    public partial string? TargetsMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTarget))]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    public partial MoveTargetRow? SelectedTarget { get; set; }

    public bool HasTarget => SelectedTarget is not null;

    /// <summary>Dossier d'accueil sur le disque choisi ; la racine du disque par défaut.</summary>
    [ObservableProperty]
    public partial string? DestinationDirectory { get; private set; }

    [ObservableProperty]
    public partial string? DestinationText { get; private set; }

    /// <summary>Un lien ne peut remplacer qu'un dossier choisi à la main : les dossiers Windows ont leur propre mécanisme.</summary>
    public bool CanLeaveLink => Source is { IsFolder: true, KnownFolder: null };

    [ObservableProperty]
    public partial bool LeaveLink { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGames))]
    public partial IReadOnlyList<GameGuide> Games { get; private set; } = [];

    public bool HasGames => Games.Count > 0;

    public override async Task ActivateAsync()
    {
        await RefreshJobsAsync();
        await RefreshKnownFoldersAsync();
        if (_draft.Take() is { } proposal)
        {
            await ChooseAsync(proposal.SourcePath, proposal.IsFolder);
        }

        await ReadGamesAsync();
    }

    [RelayCommand]
    private Task PickFolderAsync() =>
        _pickers.PickFolder("Choisir le dossier à déplacer", null) is { } path ? ChooseAsync(path, isFolder: true) : Task.CompletedTask;

    [RelayCommand]
    private Task PickFileAsync() =>
        _pickers.PickFile("Choisir le fichier à déplacer") is { } path ? ChooseAsync(path, isFolder: false) : Task.CompletedTask;

    [RelayCommand]
    private void PickDestination()
    {
        if (SelectedTarget is not { } target || _pickers.PickFolder("Choisir le dossier d'accueil", target.Target.Volume.Root) is not { } path)
        {
            return;
        }

        if (!path.StartsWith(target.Target.Volume.Root, StringComparison.OrdinalIgnoreCase))
        {
            ShowNotice(NoticeKind.Warning, $"Ce dossier n'est pas sur le disque {GaugeModel.DriveName(target.Target.Volume)}. Choisissez d'abord l'autre disque dans la liste.");
            return;
        }

        Notice = null;
        SetDestination(path);
    }

    /// <summary>Simulation, récapitulatif, puis copie vérifiée. Les originaux ne sont pas supprimés ici.</summary>
    [RelayCommand(CanExecute = nameof(CanPrepare))]
    private async Task PrepareAsync()
    {
        if (Source is not { } source || SelectedTarget is not { } target || DestinationDirectory is not { } destination)
        {
            return;
        }

        Notice = null;
        var request = new MoveRequest
        {
            Kind = source.KnownFolder is null ? MoveKind.UserItem : MoveKind.KnownFolder,
            KnownFolder = source.KnownFolder,
            SourcePath = source.Path,
            DestinationDirectory = destination,
            LeaveLink = LeaveLink && CanLeaveLink,
        };
        Simulation<MovePlan>? simulation = null;
        var outcome = await _operations.RunAsync("Préparation du déplacement", async (progress, token) =>
            simulation = await _moves.SimulateAsync(request, progress, token));
        if (outcome.Status == OperationStatus.Cancelled)
        {
            ShowNotice(NoticeKind.Information, "Préparation annulée. Rien n'a été copié ni modifié.");
        }

        if (outcome.Status == OperationStatus.Failed)
        {
            ShowNotice(NoticeKind.Warning, "Le déplacement n'a pas pu être préparé. Rien n'a été copié ni modifié.");
        }

        if (outcome.Status != OperationStatus.Completed || simulation is null)
        {
            return;
        }

        var started = false;
        var size = simulation.Plan.TotalBytes;
        var report = await _dialogs.ShowRecapAsync(
            RecapRequest.Create(simulation, size > 0 ? $"Copier {Format.Size(size)}" : "Copier", _moves.ExecuteAsync) with
            {
                Gauge = AfterCopy(target.Target.Volume, size),
                StopLabel = "Annuler la copie",
                StopText = "Annuler retire la copie incomplète. Vos fichiers d'origine restent en place.",
                InterruptionText = SafeToInterrupt,
            },
            () => started = true);
        if (started)
        {
            await RefreshAfterActionAsync();
            if (report is { Outcome: ActionOutcome.Succeeded or ActionOutcome.Partial })
            {
                ClearChoice();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task FinalizeAsync(MoveJobRow? row)
    {
        if (row is not { CanFinalize: true })
        {
            return;
        }

        await SimulateAndShowAsync(row, _moves.SimulateFinalizeAsync, async simulation =>
        {
            var gain = simulation.Recap.EstimatedGainBytes;
            return RecapRequest.Create(simulation, gain is > 0 ? $"Supprimer les originaux ({Format.Size(gain)})" : "Supprimer les originaux", _moves.FinalizeAsync) with
            {
                Gauge = await AfterDeletionAsync(row.From, gain),
                StopText = "Si vous arrêtez, les originaux déjà supprimés ne reviennent pas : leur copie vérifiée est au nouvel emplacement. Vous pourrez reprendre.",
                InterruptionText = SafeToInterruptDeletion,
            };
        });
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task RollBackAsync(MoveJobRow? row)
    {
        if (row is not { CanRollBack: true })
        {
            return;
        }

        await SimulateAndShowAsync(row, _moves.SimulateRollbackAsync, simulation => Task.FromResult(
            RecapRequest.Create(simulation, "Revenir en arrière", _moves.RollbackAsync) with
            {
                StopText = "Si vous arrêtez, vos originaux restent en place et vous pourrez terminer plus tard.",
                InterruptionText = SafeToInterrupt,
            }));
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CloseAsync(MoveJobRow? row)
    {
        if (row is not { CanClose: true })
        {
            return;
        }

        await SimulateAndShowAsync(row, _moves.SimulateCloseAsync, simulation => Task.FromResult(
            RecapRequest.Create(simulation, "Retirer de la liste", (plan, _, token) => _moves.CloseAsync(plan, token))));
    }

    /// <summary>Continue une action déjà confirmée avant l'interruption, après avoir rappelé ce qui reste à faire.</summary>
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ResumeAsync(MoveJobRow? row)
    {
        if (row is not { CanResume: true })
        {
            return;
        }

        var isDeleting = row.Job.Stage == MoveStage.DeletingOriginals;
        await SimulateAndShowAsync(
            row,
            (_, _) => Task.FromResult(new Simulation<MoveJobRow>(row, new ActionRecap
            {
                Title = $"Reprendre : {row.Name}",
                Description = row.Explanation,
                Lines = [new("Ancien emplacement", row.From), new("Nouvel emplacement", row.To)],
                Risk = isDeleting ? RiskLevel.Medium : RiskLevel.Low,
                Reversibility = isDeleting || row.Job.Stage == MoveStage.RollingBack ? Reversibility.Irreversible : Reversibility.Reversible,
            })),
            simulation => Task.FromResult(RecapRequest.Create(
                simulation,
                "Reprendre",
                (plan, progress, token) => _moves.ResumeAsync(plan.Consume().Job.Id, progress, token)) with
            {
                StopLabel = row.Job.Stage is MoveStage.DeletingOriginals or MoveStage.RollingBack ? "Arrêter" : "Annuler la copie",
                StopText = row.Job.Stage switch
                {
                    MoveStage.DeletingOriginals => "Si vous arrêtez, les originaux déjà supprimés ne reviennent pas : leur copie vérifiée est au nouvel emplacement.",
                    MoveStage.RollingBack => "Si vous arrêtez, vos originaux restent en place et vous pourrez terminer plus tard.",
                    _ => "Annuler retire la copie incomplète. Vos fichiers d'origine restent en place.",
                },
                InterruptionText = isDeleting ? SafeToInterruptDeletion : SafeToInterrupt,
            }));
    }

    [RelayCommand]
    private async Task ShowAsync(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var shown = false;
        try
        {
            shown = await _opener.ShowInExplorer(path);
        }
        catch (Exception e)
        {
            _log.Error("Ouverture de l'Explorateur", e);
        }

        if (!shown)
        {
            ShowNotice(NoticeKind.Warning, "L'Explorateur n'a pas pu montrer cet emplacement. Vérifiez que le disque est branché.");
        }
    }

    partial void OnSelectedKnownFolderChanged(KnownFolderRow? value)
    {
        if (value is null)
        {
            return;
        }

        if (!value.CanChoose)
        {
            SelectedKnownFolder = null;
            return;
        }

        var folder = value.Folder;
        _ = SetSourceAsync(new MoveSource(folder.CurrentPath, folder.DisplayName, IsFolder: true, folder.Id));
    }

    partial void OnSelectedTargetChanged(MoveTargetRow? value)
    {
        if (value is { CanChoose: false })
        {
            SelectedTarget = null;
            return;
        }

        SetDestination(value?.Target.Volume.Root);
    }

    private async Task SimulateAndShowAsync<TPlan>(
        MoveJobRow row,
        Func<Guid, CancellationToken, Task<Simulation<TPlan>>> simulate,
        Func<Simulation<TPlan>, Task<RecapRequest>> describe)
        where TPlan : class
    {
        Notice = null;
        RecapRequest request;
        try
        {
            request = await describe(await simulate(row.Job.Id, CancellationToken.None));
        }
        catch (Exception e)
        {
            _log.Error("Simulation d'un déplacement ouvert", e);
            ShowNotice(NoticeKind.Warning, "Le récapitulatif n'a pas pu être préparé. Rien n'a été modifié.");
            return;
        }

        var started = false;
        await _dialogs.ShowRecapAsync(request, () => started = true);
        if (started)
        {
            await RefreshAfterActionAsync();
        }
    }

    private async Task RefreshAfterActionAsync()
    {
        await RefreshJobsAsync();
        await RefreshKnownFoldersAsync();
    }

    private async Task RefreshJobsAsync()
    {
        try
        {
            OpenJobs = [.. (await _moves.ListOpenJobsAsync(CancellationToken.None)).OrderByDescending(j => j.UpdatedAt).Select(MoveJobRow.Create)];
            JobsAlert = null;
        }
        catch (Exception e)
        {
            _log.Error("Lecture des déplacements en cours", e);
            JobsAlert = new NoticeViewModel(
                NoticeKind.Warning,
                "Les déplacements en cours n'ont pas pu être lus. Aucun fichier n'a été touché. Relancez PC Optimizer avant tout nouveau déplacement.");
        }
    }

    private async Task RefreshKnownFoldersAsync()
    {
        try
        {
            var folders = await Task.Run(_moves.ListKnownFolders);
            KnownFolders = [.. folders.Select(f => new KnownFolderRow(f, f.BlockedReason ?? (f.IsOnSystemDrive ? null : "Déjà en dehors du disque de Windows")))];
        }
        catch (Exception e)
        {
            _log.Error("Lecture des dossiers Windows", e);
            KnownFolders = [];
        }

        // Un dossier déplacé a changé d'emplacement : l'ancien choix ne vaut plus.
        if (Source?.KnownFolder is { } known && KnownFolders.All(f => f.Folder.Id != known || f.Folder.CurrentPath != Source.Path))
        {
            ClearChoice();
        }
        else if (Source?.KnownFolder is { } same)
        {
            SelectedKnownFolder = KnownFolders.First(f => f.Folder.Id == same);
        }
    }

    private async Task ReadGamesAsync()
    {
        if (_gamesRead)
        {
            return;
        }

        _gamesRead = true;
        try
        {
            var games = await _games.DetectAsync(CancellationToken.None);
            Games =
            [
                .. games.Where(g => g.IsOnSystemDrive).GroupBy(g => g.Launcher).Select(group => new GameGuide(
                    $"Déplacez vos jeux depuis {GameMoveGuide.LauncherName(group.Key)}, sinon il ne les retrouverait plus.",
                    [.. GameMoveGuide.Steps(group.Key).Select((step, i) => $"{i + 1}. {step}")],
                    [.. group.OrderByDescending(g => g.SizeBytes ?? 0).Select(g => new GameRow(
                        g.Name, DiagnosticTexts.Standalone(Format.Size(g.SizeBytes)), GameMoveGuide.LauncherName(g.Launcher), g.InstallPath, g.IsOnSystemDrive))])),
            ];
        }
        catch (Exception e)
        {
            // Aide facultative : sans elle, la simulation refuse quand même de déplacer un jeu.
            _log.Error("Recherche des jeux", e);
        }
    }

    private async Task ChooseAsync(string path, bool isFolder)
    {
        Notice = null;

        // « Documents » choisi à la main reste un dossier Windows : son emplacement officiel doit suivre.
        var known = KnownFolders.FirstOrDefault(f => WindowsPath.AreEqual(f.Folder.CurrentPath, path));
        if (known is { CanChoose: false })
        {
            ShowNotice(NoticeKind.Warning, $"{known.Folder.DisplayName} : {known.Note}");
            return;
        }

        if (known is not null)
        {
            SelectedKnownFolder = known;
            return;
        }

        SelectedKnownFolder = null;
        var cut = path.TrimEnd('\\').LastIndexOf('\\');
        await SetSourceAsync(new MoveSource(path, cut < 0 ? path : path.TrimEnd('\\')[(cut + 1)..], isFolder, null));
    }

    private async Task SetSourceAsync(MoveSource source)
    {
        Source = source;
        LeaveLink = false;
        var previous = SelectedTarget?.Target.Volume.Root;
        var version = ++_targetsVersion;
        TargetsMessage = "Lecture des disques…";
        Targets = [];
        SelectedTarget = null;
        try
        {
            var targets = await _moves.ListTargetsAsync(source.Path, CancellationToken.None);
            if (version != _targetsVersion)
            {
                return;
            }

            Targets = [.. targets.Select(CreateTarget)];
            TargetsMessage = Targets.Count == 0
                ? "Aucun autre disque n'est branché. Branchez un disque au format NTFS, puis choisissez de nouveau ce qu'il faut déplacer."
                : null;
            SelectedTarget = Targets.FirstOrDefault(t => t.CanChoose && t.Target.Volume.Root == previous);
        }
        catch (Exception e)
        {
            _log.Error("Lecture des disques de destination", e);
            if (version == _targetsVersion)
            {
                TargetsMessage = "Les disques n'ont pas pu être lus. Rien n'a été modifié : choisissez de nouveau ce qu'il faut déplacer pour réessayer.";
            }
        }
    }

    private void ClearChoice()
    {
        SelectedKnownFolder = null;
        Source = null;
        Targets = [];
        TargetsMessage = null;
        SelectedTarget = null;
        LeaveLink = false;
    }

    private void SetDestination(string? directory)
    {
        DestinationDirectory = directory;
        DestinationText = directory is null || Source is null
            ? null
            : $"Nouvel emplacement : {directory.TrimEnd('\\')}\\{LeafOf(Source.Path)}";
    }

    private void UpdateState()
    {
        IsBusy = _operations.IsRunning;
        PrimaryAction = IsBusy ? null : new PrimaryAction("Préparer le déplacement", PrepareCommand, "Move");
    }

    private bool IsIdle() => !IsBusy;

    private bool CanPrepare() => !IsBusy && Source is not null && SelectedTarget is not null;

    private static string LeafOf(string path)
    {
        var trimmed = path.TrimEnd('\\');
        return trimmed[(trimmed.LastIndexOf('\\') + 1)..];
    }

    private static MoveTargetRow CreateTarget(MoveTarget target)
    {
        var gauge = GaugeModel.FromVolume(target.Volume);
        return new MoveTargetRow(
            target,
            gauge.Title + (gauge.Subtitle is null ? string.Empty : $", {gauge.Subtitle}"),
            gauge.IsKnown ? $"{gauge.FreeText} {gauge.TotalText}" : gauge.FreeText,
            target.Disk is null ? "Type inconnu" : DiagnosticTexts.Media(target.Disk.Media),
            [.. target.Notices.Select(n => new NoticeLine(n.Message, n.Level == TargetNoticeLevel.Blocking))]);
    }

    private static GaugeModel? AfterCopy(VolumeInfo volume, long size)
    {
        var gauge = GaugeModel.FromVolume(volume);
        if (!gauge.IsKnown || size <= 0 || size > gauge.FreeBytes)
        {
            return null;
        }

        return gauge with
        {
            FreeAfterBytes = gauge.FreeBytes - size,
            SegmentsAfter = [.. gauge.Segments, new GaugeSegment("Copie", size, GaugeTone.Marked)],
        };
    }

    private async Task<GaugeModel?> AfterDeletionAsync(string source, long? gain)
    {
        if (gain is not > 0)
        {
            return null;
        }

        try
        {
            var volume = (await _storage.ReadAsync(CancellationToken.None)).FindVolume(source);
            var gauge = volume is null ? null : GaugeModel.FromVolume(volume);
            if (gauge is not { IsKnown: true })
            {
                return null;
            }

            var used = gauge.TotalBytes!.Value - gauge.FreeBytes!.Value;
            var freed = Math.Min(gain.Value, used);
            return gauge with
            {
                FreeAfterBytes = gauge.FreeBytes + freed,
                SegmentsAfter = [new GaugeSegment("Occupé", used - freed)],
            };
        }
        catch (Exception e)
        {
            // La jauge illustre le récapitulatif ; son absence n'empêche pas de décider.
            _log.Error("Lecture des disques", e);
            return null;
        }
    }
}
