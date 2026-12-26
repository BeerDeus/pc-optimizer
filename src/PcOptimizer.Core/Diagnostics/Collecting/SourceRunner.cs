using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>
/// Exécute les sources d'une collecte en les isolant : une panne ou un délai dépassé est noté dans <see cref="Failures"/>
/// et n'arrête pas les autres. L'avancement compte les étapes réellement terminées.
/// </summary>
public sealed class SourceRunner(IProgress<OperationProgress>? progress, int stepCount, CancellationToken cancellationToken)
{
    private readonly Lock _lock = new();
    private readonly List<string> _running = [];
    private readonly List<string> _failures = [];
    private int _completed;

    /// <summary>Noms des sources en échec, en langage simple.</summary>
    public IReadOnlyList<string> Failures
    {
        get
        {
            lock (_lock)
            {
                return [.. _failures];
            }
        }
    }

    /// <summary>Note une donnée manquante sans interrompre l'étape en cours.</summary>
    public void ReportFailure(string label)
    {
        lock (_lock)
        {
            _failures.Add(label);
        }
    }

    /// <param name="message">Étape affichée pendant la lecture.</param>
    /// <param name="label">Nom simple de la donnée, ajouté aux échecs si elle est illisible.</param>
    /// <param name="fallback">Valeur renvoyée en cas d'échec.</param>
    /// <param name="timeout">Délai maximal.</param>
    /// <param name="read">Lecture asynchrone.</param>
    /// <exception cref="OperationCanceledException">Seule exception possible, si l'annulation a été demandée.</exception>
    public async Task<T> RunAsync<T>(
        string message, string label, T fallback, TimeSpan timeout, Func<CancellationToken, Task<T>> read)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _running.Add(message);
            Report();
        }

        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = source.Token;
        try
        {
            // Task.Run : une source qui travaille avant son premier « await » ne doit pas retarder les autres.
            var task = Task.Run(() => read(token), token);
            _ = task.ContinueWith(
                static finished => _ = finished.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Une panne survenue pendant l'annulation reste une annulation.
            cancellationToken.ThrowIfCancellationRequested();
            // Prévient une source trop lente qu'elle est abandonnée.
            await source.CancelAsync().ConfigureAwait(false);
            ReportFailure(label);
            return fallback;
        }
        finally
        {
            lock (_lock)
            {
                _completed++;
                _running.Remove(message);
                if (!cancellationToken.IsCancellationRequested)
                {
                    Report();
                }
            }
        }
    }

    // Appelé sous verrou pour que l'avancement ne recule jamais.
    private void Report() =>
        progress?.Report(new OperationProgress(
            Math.Min(1d, (double)_completed / stepCount),
            _running.Count > 0 ? _running[0] : _completed >= stepCount ? "Analyse terminée" : "Analyse en cours"));
}
