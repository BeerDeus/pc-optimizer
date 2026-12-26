using System.Threading.Channels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Elevation;

public enum WorkerSessionResult
{
    Completed,
    Rejected,

    /// <summary>L'application a disparu avant la fin.</summary>
    ParentGone,
}

/// <summary>
/// Côté processus administrateur : reçoit UN lot, l'exécute, puis se termine. Une demande invalide fait refuser
/// tout le lot avant la moindre action.
/// </summary>
public static class ElevatedWorkerSession
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);
    private const int ProgressIntervalMilliseconds = 100;

    public static async Task<WorkerSessionResult> RunAsync(
        Stream stream, IReadOnlyList<IElevatedRequestHandler> handlers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(handlers);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var end = new CancellationTokenSource();
        var outbox = Channel.CreateUnbounded<WorkerMessage>(new() { SingleReader = true });
        // Lecture et écriture peuvent chacune constater la première que l'application a disparu.
        var parentGone = false;
        var writer = WriteAsync(stream, outbox.Reader, stop, () => Volatile.Write(ref parentGone, true));
        var listener = Task.CompletedTask;
        var result = WorkerSessionResult.Completed;
        try
        {
            outbox.Writer.TryWrite(new HelloMessage(ElevatedProtocol.Version));
            var (batch, problem) = await ReceiveBatchAsync(stream, stop.Token).ConfigureAwait(false);
            if (batch is null)
            {
                outbox.Writer.TryWrite(new RejectedMessage(problem));
                return WorkerSessionResult.Rejected;
            }

            listener = Task.WhenAll(
                ListenAsync(stream, stop, () => Volatile.Write(ref parentGone, true), end.Token),
                HeartbeatAsync(outbox.Writer, end.Token));
            await ExecuteAsync(batch.Requests, handlers, outbox.Writer, stop.Token).ConfigureAwait(false);

            // Lu avant « terminé » : l'application ferme normalement le tube dès qu'elle reçoit ce message.
            result = Volatile.Read(ref parentGone) ? WorkerSessionResult.ParentGone : WorkerSessionResult.Completed;
            outbox.Writer.TryWrite(new DoneMessage());
        }
        finally
        {
            outbox.Writer.TryComplete();
            await end.CancelAsync().ConfigureAwait(false);

            // Une application bloquée ne lit plus : ne pas l'attendre indéfiniment.
            await Task.WhenAny(Task.WhenAll(writer, listener), Task.Delay(FlushTimeout, CancellationToken.None)).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<(BatchMessage? Batch, string Problem)> ReceiveBatchAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BatchTimeout);
        try
        {
            var message = await ElevatedProtocol.ReadAsync<ClientMessage>(
                stream, ElevatedProtocol.MaxClientMessage, timeout.Token).ConfigureAwait(false);
            if (message is not BatchMessage batch)
            {
                return (null, "Un lot de demandes était attendu.");
            }

            if (batch.Version != ElevatedProtocol.Version)
            {
                return (null, "Version différente de PC Optimizer.");
            }

            return ElevatedProtocol.FindProblem(batch.Requests) is { } problem ? (null, problem) : (batch, string.Empty);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            return (null, e is ElevatedProtocolException ? e.Message : "Aucune demande reçue.");
        }
    }

    private static async Task ExecuteAsync(
        IReadOnlyList<ElevatedRequest> requests,
        IReadOnlyList<IElevatedRequestHandler> handlers,
        ChannelWriter<WorkerMessage> outbox,
        CancellationToken cancellationToken)
    {
        ElevatedResponse? remainder = null;
        for (var i = 0; i < requests.Count; i++)
        {
            if (remainder is null && cancellationToken.IsCancellationRequested)
            {
                remainder = new() { Status = ElevatedStatus.Cancelled, Message = "Annulé avant d'avoir commencé." };
            }

            if (remainder is not null)
            {
                outbox.TryWrite(new ResponseMessage(i, remainder));
                continue;
            }

            outbox.TryWrite(new StartedMessage(i));
            var response = await HandleAsync(requests[i], handlers, new Reporter(i, outbox), cancellationToken).ConfigureAwait(false);
            outbox.TryWrite(new ResponseMessage(i, ElevatedProtocol.Bound(response)));
            if (requests[i] is CreateRestorePointRequest && response.Status == ElevatedStatus.Failed)
            {
                remainder = new()
                {
                    Status = ElevatedStatus.Failed,
                    Message = "Non exécuté : le point de restauration demandé n'a pas pu être créé.",
                };
            }
        }
    }

    private static async Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request,
        IReadOnlyList<IElevatedRequestHandler> handlers,
        IProgress<OperationProgress> progress,
        CancellationToken cancellationToken)
    {
        if (handlers.FirstOrDefault(h => h.CanHandle(request)) is not { } handler)
        {
            return new() { Status = ElevatedStatus.Failed, Message = "Cette demande n'est pas prise en charge." };
        }

        try
        {
            return await handler.HandleAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new() { Status = ElevatedStatus.Cancelled, Message = "Annulé." };
        }
        catch (Exception e)
        {
            // Dernier filet : une panne inattendue doit revenir à l'utilisateur, pas faire disparaître le processus.
            return new()
            {
                Status = ElevatedStatus.Failed,
                Message = "Une erreur inattendue a interrompu cette action.",
                Issues = [new ActionIssue(e.GetType().Name, e.Message)],
            };
        }
    }

    /// <summary>Après le lot, seul « annuler » est accepté. Tube fermé ou message invalide = arrêt du travail en cours.</summary>
    private static async Task ListenAsync(Stream stream, CancellationTokenSource stop, Action onParentGone, CancellationToken end)
    {
        try
        {
            while (await ElevatedProtocol.ReadAsync<ClientMessage>(stream, ElevatedProtocol.MaxClientMessage, end).ConfigureAwait(false)
                is CancelMessage)
            {
                await stop.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // Même conséquence qu'une fermeture propre : personne n'attend plus le résultat.
        }

        onParentGone();
        await stop.CancelAsync().ConfigureAwait(false);
    }

    private static async Task HeartbeatAsync(ChannelWriter<WorkerMessage> outbox, CancellationToken end)
    {
        try
        {
            while (true)
            {
                await Task.Delay(HeartbeatInterval, end).ConfigureAwait(false);
                outbox.TryWrite(new AliveMessage());
            }
        }
        catch (OperationCanceledException)
        {
            // Fin normale de la session.
        }
    }

    private static async Task WriteAsync(Stream stream, ChannelReader<WorkerMessage> outbox, CancellationTokenSource stop, Action onParentGone)
    {
        try
        {
            await foreach (var message in outbox.ReadAllAsync().ConfigureAwait(false))
            {
                await stream.WriteAsync(ElevatedProtocol.Encode(message, ElevatedProtocol.MaxWorkerMessage)).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // Application disparue : on arrête le travail au lieu de continuer sans témoin.
            onParentGone();
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private sealed class Reporter(int index, ChannelWriter<WorkerMessage> outbox) : IProgress<OperationProgress>
    {
        private long _last;
        private string? _message;

        public void Report(OperationProgress value)
        {
            var now = Environment.TickCount64;
            if (value.Message == _message && now - _last < ProgressIntervalMilliseconds)
            {
                return;
            }

            _last = now;
            _message = value.Message;
            outbox.TryWrite(new ProgressMessage(
                index, value.Fraction, ElevatedProtocol.Shorten(value.Message)!, ElevatedProtocol.Shorten(value.Detail)));
        }
    }
}
