using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App.ViewModels;

public delegate Task<ExecutionReport> RecapExecution(IProgress<OperationProgress> progress, CancellationToken cancellationToken);

/// <summary>Simulation prête à être montrée. L'exécution ne peut venir que d'une <see cref="Simulation{TPlan}"/>.</summary>
public sealed record RecapRequest
{
    private RecapRequest(ActionRecap recap, string confirmLabel, RecapExecution execute)
    {
        Recap = recap;
        ConfirmLabel = confirmLabel;
        Execute = execute;
    }

    public ActionRecap Recap { get; }

    /// <summary>L'action nommée, par exemple « Supprimer 3,2 Go ».</summary>
    public string ConfirmLabel { get; }

    /// <summary>État de la case « Créer un point de restauration » dans cette simulation.</summary>
    public bool CreateRestorePoint { get; init; }

    /// <summary>
    /// Refait la simulation quand la case change : le plan confirmé est toujours exactement celui qui est affiché.
    /// </summary>
    public Func<bool, CancellationToken, Task<RecapRequest>>? RestorePointChanged { get; init; }

    /// <summary>Bouton affiché pendant l'action.</summary>
    public string StopLabel { get; init; } = "Arrêter";

    /// <summary>Ce que l'arrêt fait vraiment ; <c>null</c> pour une action presque instantanée.</summary>
    public string? StopText { get; init; }

    /// <summary>Espace avant et après l'action, si le montrer aide à décider.</summary>
    public GaugeModel? Gauge { get; init; }

    /// <summary>
    /// Ce qui se passe si l'application est fermée pendant l'action. <c>null</c> = action courte ou impossible à reprendre :
    /// la fenêtre reste ouverte jusqu'à la fin.
    /// </summary>
    public string? InterruptionText { get; init; }

    internal RecapExecution Execute { get; }

    /// <summary><see cref="Simulation{TPlan}.Confirm"/> n'est appelé qu'au clic sur le bouton de confirmation.</summary>
    public static RecapRequest Create<TPlan>(
        Simulation<TPlan> simulation,
        string confirmLabel,
        Func<ConfirmedPlan<TPlan>, IProgress<OperationProgress>, CancellationToken, Task<ExecutionReport>> execute,
        bool createRestorePoint = false,
        Func<bool, CancellationToken, Task<RecapRequest>>? restorePointChanged = null)
        where TPlan : class
    {
        ArgumentNullException.ThrowIfNull(simulation);
        return new RecapRequest(simulation.Recap, confirmLabel, (progress, token) => execute(simulation.Confirm(), progress, token))
        {
            CreateRestorePoint = createRestorePoint,
            RestorePointChanged = restorePointChanged,
        };
    }
}

public interface IDialogService
{
    /// <summary>Montre le récapitulatif puis le résultat. <c>null</c> si l'utilisateur renonce ou si l'action échoue.</summary>
    /// <param name="started">Appelé quand l'utilisateur confirme : à partir de là, l'état affiché par l'écran peut avoir changé.</param>
    Task<ExecutionReport?> ShowRecapAsync(RecapRequest request, Action? started = null);
}

public enum RecapStage
{
    Review,
    Running,
    Finished,
    Failed,
}

/// <summary>Récapitulatif avant action, puis résultat vérifié, dans le même panneau.</summary>
public sealed partial class RecapViewModel : ObservableObject
{
    private readonly ILocalLog _log;
    private readonly Action? _started;
    private readonly TaskCompletionSource<ExecutionReport?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RecapRequest _request;
    private bool _createRestorePoint;

    public RecapViewModel(RecapRequest request, ILocalLog log, Action? started = null)
    {
        _started = started;
        ArgumentNullException.ThrowIfNull(request);
        _request = request;
        _createRestorePoint = request.CreateRestorePoint;
        _log = log;
        Operation = new OperationHost(log);
    }

    public Task<ExecutionReport?> Closed => _closed.Task;

    public OperationHost Operation { get; }

    public ActionRecap Recap => _request.Recap;

    public string ConfirmLabel => _request.ConfirmLabel;

    public GaugeModel? Gauge => _request.Gauge;

    public string? InterruptionText => _request.InterruptionText;

    public string StopLabel => _request.StopLabel;

    public string? StopText => _request.StopText;

    /// <summary>Issue de l'action, toujours écrite et pas seulement colorée.</summary>
    public (string Text, BadgeTone Tone) Outcome => OutcomeTexts.Describe(Report?.Outcome ?? ActionOutcome.Failed);

    public string OutcomeText => Outcome.Text;

    public BadgeTone OutcomeTone => Outcome.Tone;

    public string CancelLabel => IsBlocked ? "Fermer" : "Annuler";

    public string? GainText => Recap.EstimatedGainBytes is { } gain ? $"environ {Format.Size(gain)}" : null;

    public bool IsBlocked => !Recap.CanConfirm;

    public bool IsIrreversible => Recap.Reversibility == Reversibility.Irreversible;

    public string ReversibilityText => Recap.Reversibility switch
    {
        Reversibility.Reversible => "Vous pourrez annuler depuis l'Historique",
        Reversibility.Regenerated => "Se recrée tout seul",
        _ => "Définitif : impossible à annuler",
    };

    public bool NeedsAcknowledgement => IsIrreversible && !IsBlocked;

    /// <summary>Explique pourquoi le bouton de confirmation est inactif.</summary>
    public bool MissesAcknowledgement => NeedsAcknowledgement && !IsAcknowledged;

    public bool OffersRestorePoint => Recap.SuggestRestorePoint && !IsBlocked && _request.RestorePointChanged is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MissesAcknowledgement))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsAcknowledged { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial RecapStage Stage { get; private set; }

    /// <summary>Vrai pendant que la simulation est refaite après un changement de la case.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial bool IsRefreshing { get; private set; }

    [ObservableProperty]
    public partial ExecutionReport? Report { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public string? FreedText => Report?.FreedBytes is { } freed ? Format.Size(freed) : null;

    public bool CreateRestorePoint
    {
        get => _createRestorePoint;
        set
        {
            if (value != _createRestorePoint && !IsRefreshing && _request.RestorePointChanged is not null)
            {
                _ = RefreshAsync(value);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        Stage = RecapStage.Running;
        _started?.Invoke();
        var result = await Operation.RunAsync(Recap.Title, async (progress, token) => Report = await _request.Execute(progress, token));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(OutcomeText));
        OnPropertyChanged(nameof(OutcomeTone));
        switch (result.Status)
        {
            case OperationStatus.Completed:
                Stage = RecapStage.Finished;
                break;
            case OperationStatus.Cancelled:
                ErrorMessage = "Action arrêtée. Ce qui était déjà fait avant l'arrêt le reste.";
                Stage = RecapStage.Failed;
                break;
            default:
                ErrorMessage = result.Error is PlanExpiredException expired
                    ? expired.Message
                    : "L'action s'est arrêtée avant la fin. Une partie a pu être faite : relancez l'analyse pour voir l'état actuel. "
                      + "Le détail de l'erreur est dans le journal local.";
                Stage = RecapStage.Failed;
                break;
        }
    }

    private bool CanConfirm() =>
        Stage == RecapStage.Review
        && !IsBlocked
        && !IsRefreshing
        && (!NeedsAcknowledgement || IsAcknowledged);

    /// <summary>Renoncer avant l'action, ou fermer le résultat. Impossible pendant l'action : son bouton est « Annuler ».</summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => _closed.TrySetResult(Report);

    private bool CanClose() => Stage != RecapStage.Running;

    private async Task RefreshAsync(bool createRestorePoint)
    {
        IsRefreshing = true;
        try
        {
            _request = await _request.RestorePointChanged!(createRestorePoint, CancellationToken.None);
            _createRestorePoint = _request.CreateRestorePoint;
            IsAcknowledged = false;
        }
        catch (Exception e)
        {
            // La simulation affichée n'est plus celle qui serait exécutée : on ne laisse rien confirmer.
            _log.Error("Nouvelle simulation", e);
            ErrorMessage = "La simulation n'a pas pu être refaite. Rien n'a été modifié. Fermez ce panneau et recommencez.";
            Stage = RecapStage.Failed;
        }
        finally
        {
            IsRefreshing = false;
            OnPropertyChanged(string.Empty);
        }
    }
}
