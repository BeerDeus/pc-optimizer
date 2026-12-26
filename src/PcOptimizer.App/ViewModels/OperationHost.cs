using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App.ViewModels;

public enum OperationStatus
{
    Completed,
    Cancelled,
    Failed,

    /// <summary>Une autre opération est en cours : rien n'a été lancé.</summary>
    Busy,
}

public sealed record OperationResult(OperationStatus Status, Exception? Error = null);

/// <summary>
/// Exécute une opération longue à la fois et expose son avancement. L'opération continue si l'utilisateur change d'écran :
/// sa progression reste visible en bas de la fenêtre.
/// </summary>
public sealed partial class OperationHost(ILocalLog log) : ObservableObject
{
    private CancellationTokenSource? _cancellation;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Detail { get; private set; }

    /// <summary>Entre 0 et 1 ; sans signification si <see cref="IsIndeterminate"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    public partial double Fraction { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    public partial bool IsIndeterminate { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool IsCancelling { get; private set; }

    public string? PercentText => IsIndeterminate ? null : Format.Percent(Fraction);

    /// <summary>À appeler depuis le thread de l'interface, où l'avancement est ensuite publié.</summary>
    public async Task<OperationResult> RunAsync(
        string title,
        Func<IProgress<OperationProgress>, CancellationToken, Task> work)
    {
        if (IsRunning)
        {
            return new OperationResult(OperationStatus.Busy);
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        Title = title;
        Message = "Préparation…";
        Detail = null;
        Fraction = 0;
        IsIndeterminate = true;
        IsCancelling = false;
        IsRunning = true;

        // Une valeur publiée juste avant la fin peut arriver après : elle ne doit pas toucher l'opération suivante.
        var active = true;
        try
        {
            using var progress = new ThrottledProgress<OperationProgress>(new Progress<OperationProgress>(value =>
            {
                if (active)
                {
                    Show(value);
                }
            }));
            await work(progress, cancellation.Token);
            return new OperationResult(OperationStatus.Completed);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new OperationResult(OperationStatus.Cancelled);
        }
        catch (Exception e)
        {
            log.Error(title, e);
            return new OperationResult(OperationStatus.Failed, e);
        }
        finally
        {
            active = false;
            _cancellation = null;
            IsRunning = false;
            IsCancelling = false;
        }
    }

    public void RequestCancel()
    {
        if (CanCancel())
        {
            Cancel();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        IsCancelling = true;
        Message = "Annulation en cours…";
        Detail = null;
        _cancellation?.Cancel();
    }

    private bool CanCancel() => IsRunning && !IsCancelling;

    private void Show(OperationProgress value)
    {
        IsIndeterminate = value.Fraction is null;
        Fraction = Math.Clamp(value.Fraction ?? 0, 0, 1);
        if (!IsCancelling)
        {
            Message = value.Message;
            Detail = value.Detail;
        }
    }
}
