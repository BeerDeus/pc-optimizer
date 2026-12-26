using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.App.ViewModels;

/// <param name="Rank">Position affichée : l'ordre a un sens.</param>
/// <param name="OpenLabel"><c>null</c> = pas de bouton (écran non livré ou action hors de l'application).</param>
public sealed record PriorityActionItem(int Rank, SuggestedAction Action, string? OpenLabel)
{
    /// <summary>« Gain estimé : environ 4,1 Go » ou « Gain à mesurer ».</summary>
    public string? GainText => Action.GainText switch
    {
        null or "" => null,
        var text when text.StartsWith("gain", StringComparison.OrdinalIgnoreCase) => "G" + text[1..],
        var text => $"Gain estimé : {text}",
    };
}

public sealed partial class HomeViewModel : ScreenViewModel
{
    private const int MaxActions = 3;

    private readonly IStorageInventory _storage;
    private readonly IPriorityActionProvider _priorities;
    private readonly DiagnosticSession _session;
    private readonly INavigationService _navigation;
    private readonly IMoveService _moves;
    private readonly ILocalLog _log;
    private StorageSnapshot? _inventory;
    private bool _hasReadDisks;

    public HomeViewModel(
        IStorageInventory storage,
        IPriorityActionProvider priorities,
        DiagnosticSession session,
        INavigationService navigation,
        IElevatedClient elevated,
        IMoveService moves,
        ILocalLog log)
    {
        IsElevated = elevated.IsElevated;
        _storage = storage;
        _priorities = priorities;
        _session = session;
        _navigation = navigation;
        _moves = moves;
        _log = log;
        _session.Changed += (_, _) => ShowResult();
        _session.Operations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationHost.IsRunning))
            {
                UpdatePrimaryAction();
                if (!IsAnalyzed && _hasReadDisks)
                {
                    ShowStateWithoutAnalysis();
                }
            }
        };
        UpdatePrimaryAction();
    }

    public override string Title => "Accueil";

    public override string Description => "L'essentiel sur votre PC. Rien n'est modifié sans votre accord.";

    /// <summary>L'application a été lancée en administrateur, ce dont elle n'a pas besoin.</summary>
    public bool IsElevated { get; }

    [ObservableProperty]
    public partial string Headline { get; private set; } = "Lecture des disques…";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "Cette lecture ne modifie rien.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGauges))]
    public partial IReadOnlyList<GaugeModel> Gauges { get; private set; } = [];

    public bool HasGauges => Gauges.Count > 0;

    /// <summary>Message à la place des jauges, si aucun disque n'a pu être lu.</summary>
    [ObservableProperty]
    public partial string? GaugesMessage { get; private set; }

    /// <summary>Disque en panne : affiché dès le lancement, sans attendre une analyse.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? DiskAlert { get; private set; }

    /// <summary>Déplacement interrompu ou en attente : signalé dès l'ouverture, sinon il serait oublié.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? MoveAlert { get; private set; }

    [ObservableProperty]
    public partial bool IsAnalyzed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActions))]
    public partial IReadOnlyList<PriorityActionItem> Actions { get; private set; } = [];

    public bool HasActions => Actions.Count > 0;

    /// <summary>Relit les disques à chaque affichage : l'espace libre a pu changer.</summary>
    public override async Task ActivateAsync()
    {
        await ReadOpenMovesAsync();
        try
        {
            var inventory = await _storage.ReadAsync(CancellationToken.None);
            ShowInventory(inventory);
        }
        catch (Exception e)
        {
            _log.Error("Lecture des disques", e);
            if (!HasGauges)
            {
                GaugesMessage = "Les disques n'ont pas pu être lus. Rien n'a été modifié. L'analyse complète peut quand même être lancée.";
                ShowStateWithoutAnalysis();
            }
        }
    }

    private async Task ReadOpenMovesAsync()
    {
        if (!_navigation.CanNavigate(ScreenId.Move))
        {
            return;
        }

        try
        {
            var jobs = await _moves.ListOpenJobsAsync(CancellationToken.None);
            MoveAlert = Describe(jobs) is var (kind, text) ? new NoticeViewModel(kind, text, "Voir le déplacement", () => _navigation.Navigate(ScreenId.Move)) : null;
        }
        catch (Exception e)
        {
            _log.Error("Lecture des déplacements en cours", e);
            MoveAlert = new NoticeViewModel(
                NoticeKind.Warning, "Les déplacements en cours n'ont pas pu être lus. Aucun fichier n'a été touché.", "Voir le déplacement", () => _navigation.Navigate(ScreenId.Move));
        }
    }

    private static (NoticeKind Kind, string Text)? Describe(IReadOnlyList<MoveJob> jobs)
    {
        if (jobs.Any(j => j.Problem is not null))
        {
            return (NoticeKind.Warning, "Un déplacement doit être vérifié. Ne supprimez rien avant d'avoir lu l'explication.");
        }

        if (jobs.Any(j => j.WasInterrupted))
        {
            return (NoticeKind.Warning, "Un déplacement a été interrompu. Aucun fichier n'est perdu : vous pouvez le reprendre ou revenir en arrière.");
        }

        return jobs.Any(j => j.Stage == MoveStage.AwaitingConfirmation)
            ? (NoticeKind.Information, "Un déplacement attend votre confirmation. Tant que vous ne confirmez pas, la place n'est pas libérée.")
            : null;
    }

    [RelayCommand]
    private void Open(PriorityActionItem? item)
    {
        if (item is not null && ScreenCatalog.FromSuggestion(item.Action.Screen) is { } screen)
        {
            _navigation.Navigate(screen);
        }
    }

    [RelayCommand]
    private void OpenDiagnostic() => _navigation.Navigate(ScreenId.Diagnostic);

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        Notice = null;
        var result = await _session.AnalyzeAsync();
        switch (result.Status)
        {
            case OperationStatus.Cancelled:
                ShowNotice(NoticeKind.Information, "Analyse annulée. Rien n'a été modifié sur votre PC.");
                break;
            case OperationStatus.Failed:
                ShowNotice(NoticeKind.Warning, "L'analyse s'est arrêtée à cause d'une erreur. Rien n'a été modifié : vous pouvez la relancer.");
                break;
            default:
                break;
        }
    }

    private void UpdatePrimaryAction() => PrimaryAction = _session.Operations.IsRunning
        ? null
        : new PrimaryAction(IsAnalyzed ? "Analyser à nouveau" : "Analyser mon PC", AnalyzeCommand, IsAnalyzed ? "Refresh" : "Analyze");

    private void ShowInventory(StorageSnapshot inventory)
    {
        _inventory = inventory;
        var gauges = inventory.Volumes
            .Where(v => v.Kind is VolumeKind.Fixed or VolumeKind.Removable or VolumeKind.Unknown && (v.IsSystem || v.TotalBytes is > 0))
            .OrderByDescending(v => v.IsSystem)
            .ThenBy(v => v.Root, StringComparer.OrdinalIgnoreCase)
            .Select(GaugeModel.FromVolume)
            .ToList();

        // Jauges identiques : ne pas les remplacer, pour ne pas rejouer leur animation.
        if (!gauges.Select(g => g.AccessibleText).SequenceEqual(Gauges.Select(g => g.AccessibleText)))
        {
            Gauges = gauges;
        }

        GaugesMessage = gauges.Count == 0 ? "Aucun disque n'a pu être lu." : null;
        var failing = inventory.Disks.Where(d => d.Health.State == HealthState.Unhealthy).ToList();
        DiskAlert = failing.Count == 0
            ? null
            : new NoticeViewModel(NoticeKind.Blocking, DiagnosticTexts.UnhealthyDiskWarning([.. failing.SelectMany(d => d.DriveLetters)]));
        if (!IsAnalyzed)
        {
            ShowStateWithoutAnalysis();
        }
    }

    private void ShowStateWithoutAnalysis()
    {
        _hasReadDisks = true;
        Headline = StateBeforeAnalysis(_inventory);
        Summary = _session.Operations.IsRunning
            ? "Analyse en cours. Vous pouvez continuer à utiliser votre PC : rien n'est modifié."
            : "Lancez l'analyse pour savoir ce qui ralentit votre PC. Elle lit des informations, elle ne modifie rien.";
    }

    /// <summary>Ce que la seule lecture des disques permet d'affirmer, sans préjuger du reste.</summary>
    private static string StateBeforeAnalysis(StorageSnapshot? inventory)
    {
        if (inventory?.Disks.Any(d => d.Health.State == HealthState.Unhealthy) == true)
        {
            return "Un disque annonce une panne";
        }

        if (inventory?.Volumes.FirstOrDefault(v => v.IsSystem) is not { } system || GaugeModel.FromVolume(system) is not { IsKnown: true } gauge)
        {
            return "Votre PC n'a pas encore été analysé";
        }

        var drive = GaugeModel.DriveName(system);
        return gauge.Level switch
        {
            GaugeLevel.Critical => $"Le disque {drive} est presque plein",
            GaugeLevel.Low => $"Il reste peu de place sur {drive}",
            _ => $"Il y a de la place sur {drive}",
        };
    }

    private void ShowResult()
    {
        if (_session.Latest is not { } latest)
        {
            return;
        }

        IsAnalyzed = true;
        Headline = latest.Verdict.Headline;
        Summary = latest.Verdict.Summary;
        Actions =
        [
            .. _priorities.GetActions(latest.Snapshot, latest.Verdict)
                .Take(MaxActions)
                .Select((action, index) => new PriorityActionItem(index + 1, action, OpenLabelFor(action))),
        ];
        if (latest.Snapshot.Volumes.Count > 0)
        {
            ShowInventory(new StorageSnapshot(latest.Snapshot.Disks, latest.Snapshot.Volumes));
        }

        UpdatePrimaryAction();
    }

    private string? OpenLabelFor(SuggestedAction action) =>
        ScreenCatalog.FromSuggestion(action.Screen) is { } screen && _navigation.CanNavigate(screen)
            ? ScreenCatalog.Get(screen).OpenLabel
            : null;
}
