using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Cleaning;
using PcOptimizer.Windows.Interop;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Windows.Elevation;

/// <summary>
/// Processus administrateur, sans interface. À appeler au tout début de Program.Main, avant toute référence à WPF :
/// les DLL natives de WPF sont extraites dans un dossier que l'utilisateur peut modifier.
/// </summary>
public static class ElevatedWorker
{
    public const string Argument = "--worker-elevated";

    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(15);

    public enum ExitCode
    {
        Completed = 0,
        InvalidArguments = 2,
        NotElevated = 3,
        HardeningFailed = 4,
        Unreachable = 5,

        /// <summary>L'autre bout du tube n'est pas ce même programme.</summary>
        UntrustedParent = 6,
        Rejected = 7,
        ParentGone = 8,
        UnexpectedError = 9,
    }

    /// <summary>Vrai si le programme a été lancé comme processus administrateur : aucune fenêtre ne doit alors s'ouvrir.</summary>
    public static bool IsWorkerInvocation(string[] args) => args is [Argument, ..];

    /// <param name="otherHandlers">
    /// Gestionnaires des autres domaines, chacun enregistré explicitement. Créés seulement une fois le processus durci.
    /// </param>
    /// <returns>Code de sortie du processus.</returns>
    public static int Run(string[] args, Func<IEnumerable<IElevatedRequestHandler>>? otherHandlers = null)
    {
        try
        {
            return (int)RunCore(args, otherHandlers);
        }
        catch (Exception)
        {
            // Aucune fenêtre ni journal ici : l'application constate la fermeture du tube et l'explique à l'utilisateur.
            return (int)ExitCode.UnexpectedError;
        }
    }

    /// <summary>Gestionnaires du nettoyage, de l'hibernation et du point de restauration.</summary>
    public static IReadOnlyList<IElevatedRequestHandler> CreateSystemHandlers()
    {
        var locations = new WindowsSystemLocations();
        var files = new WindowsCleanupFileSystem();
        var guard = new PathGuard(locations, new WindowsPathResolver());
        var engine = new CleanupEngine(files, guard, locations);
        var commands = new WindowsSystemCommands(new ScratchFolderCleaner(files, guard));
        var updates = new WindowsUpdateActivity();
        return
        [
            new RestorePointHandler(new RestorePointCreator(new WindowsRestorePoints())),
            new HibernationHandler(commands, new WindowsHibernation(locations)),
            new SystemCleanupHandler(
                engine,
                new WindowsUpdateCleaner(engine, updates, new WindowsServices()),
                new WindowsOldCleaner(engine, files, locations, new BackupPrivileges()),
                new ComponentStoreCleaner(commands, updates)),
        ];
    }

    /// <summary>Connexion et session, sans le contrôle d'élévation : c'est la partie que les tests exécutent.</summary>
    internal static async Task<ExitCode> ServeAsync(
        string pipeName, Func<IReadOnlyList<IElevatedRequestHandler>> handlers, TimeSpan? connectionTimeout = null)
    {
        await using var pipe = ElevationPipe.CreateClient(pipeName);
        try
        {
            await pipe.ConnectAsync(connectionTimeout ?? ConnectionTimeout, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return ExitCode.Unreachable;
        }

        // Gardé ouvert jusqu'à la fin : tant que ce handle existe, ce numéro de processus ne peut pas être réattribué.
        using var parent = ElevationPipe.ServerProcessId(pipe) is { } id ? ProgramIdentity.OpenIfSameProgram(id) : null;
        if (parent is null)
        {
            return ExitCode.UntrustedParent;
        }

        return await ElevatedWorkerSession.RunAsync(pipe, handlers(), CancellationToken.None).ConfigureAwait(false) switch
        {
            WorkerSessionResult.Rejected => ExitCode.Rejected,
            WorkerSessionResult.ParentGone => ExitCode.ParentGone,
            _ => ExitCode.Completed,
        };
    }

    private static ExitCode RunCore(string[] args, Func<IEnumerable<IElevatedRequestHandler>>? otherHandlers)
    {
        if (args is not [Argument, var pipeName] || !ElevationPipe.IsValidName(pipeName))
        {
            return ExitCode.InvalidArguments;
        }

        // Avant tout autre appel à Windows, y compris ceux que .NET ferait pour nous.
        if (!NativeLibraryHardening.TryApply())
        {
            return ExitCode.HardeningFailed;
        }

        if (!Environment.IsPrivilegedProcess)
        {
            return ExitCode.NotElevated;
        }

        return Task.Run(() => ServeAsync(pipeName, () => [.. CreateSystemHandlers(), .. otherHandlers?.Invoke() ?? []]))
            .GetAwaiter().GetResult();
    }
}
