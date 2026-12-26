using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.App.Services;

public sealed record DiagnosticResult(DiagnosticSnapshot Snapshot, Verdict Verdict);

/// <summary>Dernière analyse, partagée par l'Accueil et le Diagnostic.</summary>
public sealed class DiagnosticSession(
    IDiagnosticCollector collector,
    IVerdictEngine verdictEngine,
    IElevatedClient elevated,
    OperationHost operations)
{
    public event EventHandler? Changed;

    /// <summary><c>null</c> tant qu'aucune analyse n'est allée au bout.</summary>
    public DiagnosticResult? Latest { get; private set; }

    public OperationHost Operations { get; } = operations;

    public Task<OperationResult> AnalyzeAsync() => Operations.RunAsync("Analyse du PC", async (progress, token) =>
    {
        var snapshot = await collector.CollectAsync(progress, token);
        await PublishAsync(snapshot, token);
    });

    /// <summary>Une fenêtre d'accord administrateur, puis une lecture seule. Le statut distingue refus et échec.</summary>
    public async Task<(OperationResult Operation, ElevatedStatus? Status, string? Reason)> ReadMoreAsync()
    {
        if (Latest is not { } latest)
        {
            return (new OperationResult(OperationStatus.Busy), null, null);
        }

        ElevatedStatus? status = null;
        string? reason = null;
        var operation = await Operations.RunAsync("Lecture détaillée", async (progress, token) =>
        {
            var responses = await elevated.SendAsync([new ReadDeepDiagnosticsRequest()], progress, token);
            var response = responses.Count > 0 ? responses[0] : null;
            reason = response?.Message;
            status = response switch
            {
                null => ElevatedStatus.Failed,
                { Status: ElevatedStatus.Succeeded or ElevatedStatus.Partial, DeepDiagnostics: null } => ElevatedStatus.Failed,
                _ => response.Status,
            };
            if (status is ElevatedStatus.Succeeded or ElevatedStatus.Partial)
            {
                await PublishAsync(DiskHealthEvaluator.Merge(latest.Snapshot, response!.DeepDiagnostics!), token);
            }
        });
        return (operation, status, reason);
    }

    private async Task PublishAsync(DiagnosticSnapshot snapshot, CancellationToken token)
    {
        var verdict = await Task.Run(() => verdictEngine.Evaluate(snapshot), token);
        token.ThrowIfCancellationRequested();
        Latest = new DiagnosticResult(snapshot, verdict);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
