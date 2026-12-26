using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Récapitulatif piloté par le test : l'utilisateur fictif lit, coche si nécessaire, puis confirme ou renonce.</summary>
internal sealed class FakeDialogs(FakeServices log) : IDialogService
{
    public bool Confirms { get; set; } = true;

    public List<RecapRequest> Shown { get; } = [];

    /// <summary>Action de l'utilisateur sur le panneau, avant sa décision.</summary>
    public Func<RecapViewModel, Task>? Before { get; set; }

    public async Task<ExecutionReport?> ShowRecapAsync(RecapRequest request, Action? started = null)
    {
        Shown.Add(request);
        var dialog = new RecapViewModel(request, log, started);
        if (Before is not null)
        {
            await Before(dialog);
        }

        if (Confirms)
        {
            dialog.IsAcknowledged = true;
            if (dialog.ConfirmCommand.CanExecute(null))
            {
                await dialog.ConfirmCommand.ExecuteAsync(null);
            }
        }

        dialog.CloseCommand.Execute(null);
        return await dialog.Closed;
    }
}
