using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Elevation;

/// <summary>Délais au-delà desquels le processus administrateur est considéré comme perdu.</summary>
public sealed record ElevatedClientLimits
{
    /// <summary>Le processus donne signe de vie toutes les 5 secondes.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Après une annulation : laisse le temps de relancer les services et de fermer proprement.</summary>
    public TimeSpan CancellationGrace { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>Côté application : envoie un lot et rend toujours une réponse par demande, sans attente infinie.</summary>
public static class ElevatedClientSession
{
    public static async Task<IReadOnlyList<ElevatedResponse>> RunAsync(
        Stream stream,
        IReadOnlyList<ElevatedRequest> requests,
        IProgress<OperationProgress>? progress,
        ElevatedClientLimits? limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(requests);
        limits ??= new ElevatedClientLimits();
        if (ElevatedProtocol.FindProblem(requests) is { } problem)
        {
            return All(requests, ElevatedStatus.Failed, problem);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return All(requests, ElevatedStatus.Cancelled, "Annulé avant d'avoir commencé.");
        }

        var state = new State(requests.Count);
        using var closing = new CancellationTokenSource();
        var cancelRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => cancelRequested.TrySetResult());
        try
        {
            await SendAsync(stream, new BatchMessage(ElevatedProtocol.Version, requests), limits.Silence, closing.Token).ConfigureAwait(false);
            await ReceiveAsync(stream, state, progress, limits, cancelRequested.Task, closing.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Tube fermé ou message invalide : ce qui manque est expliqué par Complete.
        }
        finally
        {
            await closing.CancelAsync().ConfigureAwait(false);
        }

        return state.Complete(cancellationToken.IsCancellationRequested);
    }

    public static IReadOnlyList<ElevatedResponse> All(IReadOnlyList<ElevatedRequest> requests, ElevatedStatus status, string message)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return [.. requests.Select(_ => new ElevatedResponse { Status = status, Message = message })];
    }

    private static async Task ReceiveAsync(
        Stream stream,
        State state,
        IProgress<OperationProgress>? progress,
        ElevatedClientLimits limits,
        Task cancelRequested,
        CancellationToken closing)
    {
        Task? grace = null;
        var greeted = false;
        while (true)
        {
            var reading = ElevatedProtocol.ReadAsync<WorkerMessage>(stream, ElevatedProtocol.MaxWorkerMessage, closing);
            using var silenceEnd = CancellationTokenSource.CreateLinkedTokenSource(closing);
            var silence = Task.Delay(limits.Silence, silenceEnd.Token);
            while (!reading.IsCompleted)
            {
                var first = await Task.WhenAny(reading, silence, grace ?? cancelRequested).ConfigureAwait(false);
                if (first == silence || (grace is not null && first == grace))
                {
                    return;
                }

                if (first == cancelRequested && grace is null)
                {
                    grace = Task.Delay(limits.CancellationGrace, closing);
                    await SendAsync(stream, new CancelMessage(), limits.CancellationGrace, closing).ConfigureAwait(false);
                }
            }

            await silenceEnd.CancelAsync().ConfigureAwait(false);
            var message = await reading.ConfigureAwait(false);
            if (!greeted)
            {
                if (message is not HelloMessage { Version: ElevatedProtocol.Version })
                {
                    return;
                }

                greeted = true;
            }
            else if (message is null or DoneMessage || !state.Accept(message, progress))
            {
                return;
            }
        }
    }

    /// <summary>Sous Windows, l'écriture dans un tube attend que l'autre côté lise : sans délai, un processus figé bloquerait l'application.</summary>
    private static async Task SendAsync(Stream stream, ClientMessage message, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        await stream.WriteAsync(ElevatedProtocol.Encode(message, ElevatedProtocol.MaxClientMessage), deadline.Token).ConfigureAwait(false);
        await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
    }

    private sealed class State(int count)
    {
        private readonly ElevatedResponse?[] _responses = new ElevatedResponse?[count];
        private int _started = -1;
        private string? _rejection;

        /// <returns>Faux si la session doit s'arrêter.</returns>
        public bool Accept(WorkerMessage message, IProgress<OperationProgress>? progress)
        {
            switch (message)
            {
                case AliveMessage:
                    return true;
                case StartedMessage started when started.Index > _started && started.Index < count:
                    _started = started.Index;
                    return true;
                case ProgressMessage step when step.Index >= 0 && step.Index < count:
                    double? fraction = step.Fraction is { } value ? (step.Index + Math.Clamp(value, 0, 1)) / count : null;
                    progress?.Report(new(fraction, step.Message, step.Detail));
                    return true;
                case ResponseMessage response when response.Index >= 0 && response.Index < count && _responses[response.Index] is null:
                    _responses[response.Index] = response.Response;
                    return true;
                case RejectedMessage rejected:
                    _rejection = "Le processus administrateur a refusé la demande : " + rejected.Reason;
                    return false;
                default:
                    return false;
            }
        }

        public IReadOnlyList<ElevatedResponse> Complete(bool cancelled) =>
            [.. _responses.Select((response, index) => response ?? Missing(index, cancelled))];

        private ElevatedResponse Missing(int index, bool cancelled)
        {
            if (_rejection is not null)
            {
                return new() { Status = ElevatedStatus.Failed, Message = _rejection };
            }

            if (index <= _started)
            {
                return new()
                {
                    Status = ElevatedStatus.Failed,
                    IsUncertain = true,
                    Message = "Le processus administrateur s'est arrêté avant de répondre : on ne sait pas si cette action est allée "
                        + "jusqu'au bout. Relancez l'analyse pour voir l'état réel.",
                };
            }

            return cancelled
                ? new() { Status = ElevatedStatus.Cancelled, Message = "Annulé avant d'avoir commencé." }
                : new()
                {
                    Status = ElevatedStatus.Failed,
                    Message = "Le processus administrateur s'est arrêté avant de commencer cette action.",
                };
        }
    }
}
