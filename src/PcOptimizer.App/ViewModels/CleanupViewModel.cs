using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App.ViewModels;

public sealed record CleanupItemRow(string Path, string Size);

/// <summary>Une ligne de l'écran Nettoyage.</summary>
public sealed partial class CleanupRow : ObservableObject
{
    private readonly Action _selectionChanged;

    public CleanupRow(CategoryAnalysis analysis, bool isSelected, Action selectionChanged)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        Analysis = analysis;
        _selectionChanged = selectionChanged;
        IsSelected = isSelected && CanSelect;
    }

    public CategoryAnalysis Analysis { get; }

    public CleanupCategory Category => Analysis.Category;

    /// <summary>
    /// L'ancienne version de Windows doit être mesurée d'abord : elle peut contenir des fichiers personnels
    /// qu'il faut annoncer avant de la supprimer.
    /// </summary>
    public bool NeedsMeasure => Category.Id == CleanupCategoryId.WindowsOld
        && Analysis.Availability != CategoryAvailability.Empty
        && Analysis.PersonalFileCount is null;

    public bool CanSelect => !NeedsMeasure
        && Analysis.Availability is CategoryAvailability.Available or CategoryAvailability.SizeUnknown;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string SizeText => Analysis.Availability switch
    {
        CategoryAvailability.Empty => "Rien à nettoyer",
        _ when Analysis.EstimatedBytes is null => DiagnosticTexts.Unknown,
        _ => Format.Size(Analysis.EstimatedBytes),
    };

    public string? CountText => Analysis.Availability == CategoryAvailability.Available && Analysis.ItemCount is > 0 and var count
        ? DiagnosticTexts.Plural(count, "élément", "éléments")
        : null;

    public string ReversibilityText => Category.Reversibility switch
    {
        Reversibility.Regenerated => "Se recrée tout seul",
        Reversibility.Reversible => "Annulable",
        _ => "Définitif : impossible à annuler",
    };

    public bool IsIrreversible => Category.Reversibility == Reversibility.Irreversible;

    public string? Note => NeedsMeasure
        ? "À mesurer d'abord, avec l'accord de Windows, pour pouvoir la choisir : elle peut contenir d'anciens fichiers personnels."
        : Analysis.Note;

    /// <summary>Fichiers personnels trouvés dans Windows.old : mis en évidence, car leur suppression serait une perte réelle.</summary>
    public string? PersonalFilesText => Analysis.PersonalFileCount is > 0 and var count
        ? $"Contient {DiagnosticTexts.Plural(count, "fichier personnel", "fichiers personnels")} de votre ancien Windows"
          + (Analysis.PersonalFileBytes is null ? string.Empty : $" ({Format.Size(Analysis.PersonalFileBytes)})")
          + ". Récupérez dans Windows.old\\Users ce que vous voulez garder avant de la supprimer."
        : null;

    public IReadOnlyList<CleanupItemRow> LargestItems { get; private init; } = [];

    public static CleanupRow Create(CategoryAnalysis analysis, bool isSelected, Action selectionChanged)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        return new(analysis, isSelected, selectionChanged)
        {
            LargestItems = [.. analysis.LargestItems.Select(i => new CleanupItemRow(i.Path, Format.Size(i.SizeBytes)))],
        };
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && !CanSelect)
        {
            IsSelected = false;
            return;
        }

        _selectionChanged();
    }
}

public sealed partial class CleanupViewModel : ScreenViewModel
{
    private readonly ICleanupService _cleanup;
    private readonly IHibernationService _hibernation;
    private readonly IStorageInventory _storage;
    private readonly IDialogService _dialogs;
    private readonly AppSettingsService _settings;
    private readonly OperationHost _operations;
    private readonly ILocalLog _log;
    private VolumeInfo? _volume;
    private HibernationStatus? _hibernationStatus;
    private bool _isUpdating;

    public CleanupViewModel(
        ICleanupService cleanup,
        IHibernationService hibernation,
        IStorageInventory storage,
        IDialogService dialogs,
        AppSettingsService settings,
        OperationHost operations,
        ILocalLog log)
    {
        _cleanup = cleanup;
        _hibernation = hibernation;
        _storage = storage;
        _dialogs = dialogs;
        _settings = settings;
        _operations = operations;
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

    public override string Title => "Nettoyage";

    public override string Description => "Supprimez ce qui ne sert plus. Rien n'est supprimé avant votre confirmation.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    public partial IReadOnlyList<CleanupRow> Rows { get; private set; } = [];

    public bool HasResult => Rows.Count > 0;

    public bool ShowEmptyState => !HasResult;

    [ObservableProperty]
    public partial string EmptyTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    [NotifyCanExecuteChangedFor(nameof(CleanCommand))]
    [NotifyCanExecuteChangedFor(nameof(MeasureCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectRecommendedCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeHibernationCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial GaugeModel? Gauge { get; private set; }

    [ObservableProperty]
    public partial string SelectionText { get; private set; } = string.Empty;

    /// <summary>Des catégories ne se mesurent qu'avec l'accord administrateur.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MeasureCommand))]
    public partial bool NeedsAdministrator { get; private set; }

    /// <summary>Disque de Windows en panne : le nettoyage est bloqué, et on dit pourquoi avant même le récapitulatif.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? DiskAlert { get; private set; }

    [ObservableProperty]
    public partial string HibernationText { get; private set; } = "Lecture du réglage…";

    [ObservableProperty]
    public partial string? HibernationSize { get; private set; }

    /// <summary><c>null</c> si l'état est illisible : on ne propose pas de changer un réglage inconnu.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangeHibernationCommand))]
    public partial string? HibernationActionLabel { get; private set; }

    public override async Task ActivateAsync()
    {
        await ReadVolumeAsync();
        await ReadHibernationAsync();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AnalyzeAsync()
    {
        Notice = null;
        await RunAnalysisAsync("Analyse du nettoyage", (progress, token) => _cleanup.AnalyzeAsync(progress, token), keepSelection: false);
    }

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private async Task MeasureAsync()
    {
        Notice = null;
        var current = Rows.Select(r => r.Analysis).ToList();
        await RunAnalysisAsync("Mesure avec l'accord de Windows", (progress, token) => _cleanup.AnalyzeElevatedAsync(current, progress, token), keepSelection: true);
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void SelectRecommended()
    {
        _isUpdating = true;
        foreach (var row in Rows)
        {
            row.IsSelected = row.Category.Recommended && row.CanSelect;
        }

        _isUpdating = false;
        UpdateSelection();
    }

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        Notice = null;
        var selected = Rows.Where(r => r.IsSelected).Select(r => r.Analysis).ToList();
        var restorePoint = _settings.Current.RestorePointByDefault && selected.Exists(a => a.Category.SuggestRestorePoint);
        RecapRequest request;
        try
        {
            request = await SimulateAsync(selected, restorePoint, CancellationToken.None);
        }
        catch (Exception e)
        {
            _log.Error("Simulation du nettoyage", e);
            ShowNotice(NoticeKind.Warning, "Le récapitulatif n'a pas pu être préparé. Rien n'a été supprimé.");
            return;
        }

        var confirmed = false;
        var report = await _dialogs.ShowRecapAsync(request, () => confirmed = true);
        if (confirmed || report is not null)
        {
            // Même après un échec : une partie a pu être supprimée, les tailles affichées ne sont plus vraies.
            await ReadVolumeAsync();
            await RunAnalysisAsync("Analyse du nettoyage", (progress, token) => _cleanup.AnalyzeAsync(progress, token), keepSelection: false, isAfterCleanup: true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeHibernation))]
    private async Task ChangeHibernationAsync()
    {
        Notice = null;
        if (_hibernationStatus is not { IsEnabled: { } enabled } status)
        {
            return;
        }

        var simulation = _hibernation.Simulate(status, !enabled);
        await _dialogs.ShowRecapAsync(RecapRequest.Create(
            simulation,
            enabled ? "Désactiver" : "Réactiver",
            (plan, _, token) => _hibernation.ExecuteAsync(plan, token)));
        await ReadHibernationAsync();
        await ReadVolumeAsync();
    }

    private async Task<RecapRequest> SimulateAsync(IReadOnlyList<CategoryAnalysis> selected, bool restorePoint, CancellationToken token)
    {
        var simulation = await _cleanup.SimulateAsync(selected, restorePoint, token);
        var gain = simulation.Recap.EstimatedGainBytes;
        return RecapRequest.Create(
            simulation,
            gain is > 0 ? $"Supprimer {Format.Size(gain)}" : "Nettoyer",
            _cleanup.ExecuteAsync,
            restorePoint,
            (value, cancellation) => SimulateAsync(selected, value, cancellation)) with
        {
            StopText = "Vous pouvez arrêter à tout moment. Ce qui est déjà supprimé ne reviendra pas.",
        };
    }

    private async Task RunAnalysisAsync(
        string title,
        Func<IProgress<OperationProgress>, CancellationToken, Task<IReadOnlyList<CategoryAnalysis>>> analyze,
        bool keepSelection,
        bool isAfterCleanup = false)
    {
        IReadOnlyList<CategoryAnalysis>? analyses = null;
        var result = await _operations.RunAsync(title, async (progress, token) => analyses = await analyze(progress, token));
        if (result.Status == OperationStatus.Completed && analyses is not null)
        {
            ShowRows(analyses, keepSelection);
        }
        else if (isAfterCleanup)
        {
            // Les tailles d'avant le nettoyage sont fausses : mieux vaut une liste vide.
            ShowRows([], keepSelection: false);
            ShowNotice(NoticeKind.Information, "Le nettoyage est fait, mais les nouvelles tailles n'ont pas été mesurées. Relancez l'analyse pour les voir.");
        }
        else if (result.Status == OperationStatus.Cancelled)
        {
            ShowNotice(NoticeKind.Information, "Analyse annulée. Rien n'a été supprimé.");
        }
        else if (result.Status == OperationStatus.Failed)
        {
            ShowNotice(NoticeKind.Warning, "L'analyse s'est arrêtée à cause d'une erreur. Rien n'a été supprimé : vous pouvez la relancer.");
        }
    }

    private void ShowRows(IReadOnlyList<CategoryAnalysis> analyses, bool keepSelection)
    {
        var selected = Rows.Where(r => r.IsSelected).Select(r => r.Category.Id).ToHashSet();
        _isUpdating = true;
        Rows =
        [
            .. analyses.Select(a => CleanupRow.Create(
                a,
                keepSelection
                    ? selected.Contains(a.Category.Id)
                    : a.Category.SelectedByDefault && a.Availability == CategoryAvailability.Available,
                UpdateSelection)),
        ];
        _isUpdating = false;
        NeedsAdministrator = analyses.Any(a => a.Availability == CategoryAvailability.SizeUnknown);
        UpdateSelection();
        UpdateState();
    }

    private void UpdateSelection()
    {
        if (_isUpdating)
        {
            return;
        }

        var selected = Rows.Where(r => r.IsSelected).ToList();
        var known = selected.Sum(r => r.Analysis.EstimatedBytes ?? 0);
        var hasUnknown = selected.Exists(r => r.Analysis.EstimatedBytes is null);
        SelectionText = selected.Count == 0
            ? "Aucune catégorie cochée"
            : DiagnosticTexts.Plural(selected.Count, "catégorie cochée", "catégories cochées")
              + (known > 0 ? $", environ {Format.Size(known)}" : string.Empty)
              + (hasUnknown ? known > 0 ? ", plus une taille inconnue" : ", taille inconnue" : string.Empty);

        // La Corbeille peut concerner plusieurs disques : sa note l'indique, et la jauge de C: ne compte alors pas sa part.
        var onSystemDisk = selected
            .Where(r => r.Category.Id != CleanupCategoryId.RecycleBin || r.Analysis.Note is null)
            .Sum(r => r.Analysis.EstimatedBytes ?? 0);
        Gauge = _volume is null ? null : BuildGauge(GaugeModel.FromVolume(_volume), onSystemDisk);
        CleanCommand.NotifyCanExecuteChanged();
    }

    private void UpdateState()
    {
        IsBusy = _operations.IsRunning;
        PrimaryAction = IsBusy ? null
            : HasResult ? new PrimaryAction("Nettoyer la sélection", CleanCommand, "Cleanup")
            : new PrimaryAction("Analyser C:", AnalyzeCommand, "Analyze");
        EmptyTitle = IsBusy ? "Analyse en cours" : "Rien n'a encore été mesuré";
        EmptyText = IsBusy
            ? "Les catégories s'afficheront ici avec leur taille. Rien n'est supprimé pendant l'analyse."
            : "L'analyse mesure les fichiers que Windows et vos programmes n'utilisent plus. Vous choisissez ensuite quoi supprimer. "
              + "Vos documents, vos photos et vos mots de passe ne sont pas concernés. La Corbeille et l'ancien Windows ne sont vidés que si vous les cochez.";
    }

    private bool IsIdle() => !IsBusy;

    private bool CanMeasure() => !IsBusy && NeedsAdministrator;

    private bool CanClean() => !IsBusy && Rows.Any(r => r.IsSelected);

    private bool CanChangeHibernation() => !IsBusy && HibernationActionLabel is not null;

    private async Task ReadVolumeAsync()
    {
        try
        {
            var inventory = await _storage.ReadAsync(CancellationToken.None);
            _volume = inventory.Volumes.FirstOrDefault(v => v.IsSystem);
            DiskAlert = _volume is not null && inventory.HealthOf(_volume) == HealthState.Unhealthy
                ? new NoticeViewModel(NoticeKind.Blocking, "Le disque de Windows annonce une panne : le nettoyage est bloqué. Sauvegardez d'abord vos fichiers importants sur un autre support.")
                : null;
        }
        catch (Exception e)
        {
            _log.Error("Lecture des disques", e);
            _volume = null;
        }

        UpdateSelection();
    }

    private async Task ReadHibernationAsync()
    {
        try
        {
            _hibernationStatus = await _hibernation.ReadAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            _log.Error("Lecture de la mise en veille prolongée", e);
            _hibernationStatus = null;
        }

        HibernationSize = _hibernationStatus is { IsEnabled: true, FileSizeBytes: > 0 and var size } ? Format.Size(size) : null;
        HibernationActionLabel = _hibernationStatus?.IsEnabled switch
        {
            true => "Désactiver…",
            false => "Réactiver…",
            null => null,
        };
        HibernationText = _hibernationStatus?.IsEnabled switch
        {
            true => "Windows réserve un gros fichier pour enregistrer votre session avant de couper complètement le PC. "
                + "La désactiver libère cette place, mais supprime aussi le démarrage rapide"
                + (_hibernationStatus.IsLaptop == false
                    ? "."
                    : ". Sur un portable, une batterie vide pendant la veille ferait alors perdre le travail non enregistré.")
                + " Dans le doute, laissez-la activée.",
            false => "La mise en veille prolongée est désactivée : elle n'occupe pas de place. Vous pouvez la réactiver.",
            null => "L'état de ce réglage est inconnu : PC Optimizer ne propose pas de le changer.",
        };
    }

    private static GaugeModel BuildGauge(GaugeModel gauge, long recoverable)
    {
        if (!gauge.IsKnown || recoverable <= 0)
        {
            return gauge;
        }

        var used = gauge.TotalBytes!.Value - gauge.FreeBytes!.Value;
        var marked = Math.Min(recoverable, used);
        return gauge with
        {
            Segments = [new("Resterait occupé", used - marked), new("Récupérable, estimation", marked, GaugeTone.Marked)],
        };
    }
}
