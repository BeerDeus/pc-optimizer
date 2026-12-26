namespace PcOptimizer.Windows.Startup;

/// <summary>
/// Thread dédié pour les objets COM du shell et du Planificateur : ils y sont créés, utilisés et libérés,
/// sans jamais occuper le thread de l'interface.
/// </summary>
internal static class StaThread
{
    public static Task<T> Run<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (OperationCanceledException e)
            {
                completion.SetCanceled(e.CancellationToken);
            }
            catch (Exception e)
            {
                // Transmise à l'appelant : une exception non gérée sur ce thread fermerait l'application.
                completion.SetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "Programmes au démarrage",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
