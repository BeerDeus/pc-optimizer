namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>
/// Exécute une lecture système bloquante sur son propre thread, avec un délai maximal.
/// Un appel Windows bloqué (lecteur réseau absent, WMI en panne) ne peut pas être interrompu : il est abandonné,
/// et se terminera seul, sans retarder ni l'analyse ni l'annulation.
/// </summary>
public static class BoundedRead
{
    /// <exception cref="TimeoutException">Délai dépassé.</exception>
    /// <exception cref="OperationCanceledException">Annulation demandée.</exception>
    public static async Task<T> RunAsync<T>(Func<CancellationToken, T> read, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Le jeton interne prévient aussi une lecture abandonnée pour cause de délai, afin qu'elle s'arrête dès que possible.
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = source.Token;
        var task = Task.Factory.StartNew(
            () => read(token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var result = await task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            source.Dispose();
            return result;
        }
        catch
        {
            await source.CancelAsync().ConfigureAwait(false);
            _ = task.ContinueWith(
                finished =>
                {
                    // L'exception d'une lecture abandonnée n'intéresse plus personne : la consulter évite qu'elle soit signalée.
                    _ = finished.Exception;
                    source.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>Comme <see cref="RunAsync"/>, mais une panne ou un délai dépassé donne <paramref name="fallback"/>.</summary>
    public static async Task<T> TryRunAsync<T>(
        Func<CancellationToken, T> read, T fallback, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(read, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Source muette : la donnée restera « inconnue ».
            return fallback;
        }
    }
}
