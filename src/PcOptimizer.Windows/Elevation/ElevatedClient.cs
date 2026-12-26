using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

/// <summary>Relance PC Optimizer en administrateur (une fenêtre UAC) et lui confie un lot de demandes.</summary>
public sealed class ElevatedClient : IElevatedClient
{
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<string, Process?> _launch;
    private readonly Func<string?> _findProblem;
    private readonly ElevatedClientLimits? _limits;

    public ElevatedClient()
        : this(LaunchElevated, null, LaunchSurroundingsReader.FindProblem)
    {
    }

    /// <param name="launch">Lance le travailleur pour ce nom de tube ; remplacé dans les tests, qui n'élèvent jamais leurs droits.</param>
    /// <param name="findProblem">Dernier contrôle avant l'élévation : une raison rendue interdit de lancer.</param>
    internal ElevatedClient(Func<string, Process?> launch, ElevatedClientLimits? limits, Func<string?>? findProblem = null)
    {
        _launch = launch;
        _findProblem = findProblem ?? (static () => null);
        _limits = limits;
    }

    public bool IsElevated => Environment.IsPrivilegedProcess;

    public Task<IReadOnlyList<ElevatedResponse>> SendAsync(
        IReadOnlyList<ElevatedRequest> requests, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return requests.Count == 0
            ? Task.FromResult<IReadOnlyList<ElevatedResponse>>([])
            : Task.Run(() => RunAsync(requests, progress, cancellationToken), CancellationToken.None);
    }

    private async Task<IReadOnlyList<ElevatedResponse>> RunAsync(
        IReadOnlyList<ElevatedRequest> requests, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        IReadOnlyList<ElevatedResponse> All(ElevatedStatus status, string message) => ElevatedClientSession.All(requests, status, message);
        if (cancellationToken.IsCancellationRequested)
        {
            return All(ElevatedStatus.Cancelled, "Annulé avant d'avoir commencé.");
        }

        if (_findProblem() is { } problem)
        {
            return All(ElevatedStatus.Failed, problem);
        }

        var name = ElevationPipe.CreateName();
        try
        {
            await using var pipe = ElevationPipe.CreateServer(name);
            progress?.Report(new(null, "En attente de l'accord administrateur de Windows"));
            using var process = _launch(name);
            if (process is null)
            {
                return All(ElevatedStatus.Failed, "Le processus administrateur n'a pas pu être lancé.");
            }

            if (!await ConnectAsync(pipe, process, cancellationToken).ConfigureAwait(false))
            {
                return cancellationToken.IsCancellationRequested
                    ? All(ElevatedStatus.Cancelled, "Annulé avant d'avoir commencé.")
                    : All(ElevatedStatus.Failed, DescribeSilence(process));
            }

            // Un autre programme a pu se connecter le premier : on ne lui parle pas.
            if (ElevationPipe.ClientProcessId(pipe) != process.Id)
            {
                return All(ElevatedStatus.Failed, "Un autre programme a répondu à la place de PC Optimizer. Par sécurité, rien n'a été demandé.");
            }

            var responses = await ElevatedClientSession.RunAsync(pipe, requests, progress, _limits, cancellationToken).ConfigureAwait(false);
            return ExitCodeOf(process) is { } code and not 0
                ? [.. responses.Select(r => r.Status == ElevatedStatus.Failed ? r with { Message = $"{r.Message} (code {code})" } : r)]
                : responses;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ElevationNative.ErrorCancelled)
        {
            return All(ElevatedStatus.Declined, "L'accord administrateur a été refusé.");
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return All(ElevatedStatus.Failed, "Le processus administrateur n'a pas pu être utilisé. " + e.Message);
        }
    }

    private static async Task<bool> ConnectAsync(NamedPipeServerStream pipe, Process process, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectionTimeout);
        var connection = pipe.WaitForConnectionAsync(timeout.Token);
        _ = StopWaitingOnExitAsync(process, timeout);
        try
        {
            await connection.ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            return false;
        }
        finally
        {
            await timeout.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Le code de sortie (<see cref="ElevatedWorker.ExitCode"/>) permet de comprendre une panne sans journal côté administrateur.</summary>
    private static string DescribeSilence(Process process) => ExitCodeOf(process) is { } code
        ? $"Le processus administrateur s'est fermé avant de répondre (code {code})."
        : "Le processus administrateur n'a pas répondu.";

    private static int? ExitCodeOf(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // Processus d'un autre compte : son code n'est pas toujours lisible.
            return null;
        }
    }

    /// <summary>Inutile d'attendre trente secondes un processus déjà fermé.</summary>
    private static async Task StopWaitingOnExitAsync(Process process, CancellationTokenSource waiting)
    {
        try
        {
            await process.WaitForExitAsync(waiting.Token).ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            // Surveillance impossible ou devenue inutile : le délai de connexion prend le relais.
        }
    }

    private static Process? LaunchElevated(string pipeName)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Emplacement de PC Optimizer introuvable.");
        return Process.Start(new ProcessStartInfo(executable, $"{ElevatedWorker.Argument} {pipeName}")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory,
        });
    }
}
