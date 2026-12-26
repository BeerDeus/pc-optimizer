namespace PcOptimizer.Core.Cleaning;

/// <summary>Contenu de la Corbeille sur un disque.</summary>
public sealed record RecycleBinUsage(string Root, long Bytes, long Items);

public interface IRecycleBin
{
    /// <summary>Un résultat par disque fixe lisible. Un disque sans Corbeille est omis.</summary>
    IReadOnlyList<RecycleBinUsage> Query();

    /// <summary>Vide la Corbeille de l'utilisateur courant sur ce disque, sans fenêtre ni son. Définitif.</summary>
    /// <exception cref="IOException">Windows a refusé.</exception>
    void Empty(string root);
}

public interface IRunningPrograms
{
    /// <summary>Vrai si le programme tourne dans cette session. En cas de doute, la réponse est vrai.</summary>
    bool IsRunning(string processName);
}

public enum UpdateActivity
{
    None,
    Installing,
    RebootPending,

    /// <summary>État illisible : traité comme une interdiction par le nettoyage.</summary>
    Unknown,
}

public interface IUpdateActivityReader
{
    UpdateActivity Read();
}

public enum ServiceRunState
{
    /// <summary>Service absent de cette édition de Windows.</summary>
    Missing,
    Stopped,
    Running,

    /// <summary>Démarrage, arrêt ou pause en cours.</summary>
    Changing,
}

/// <summary>Arrêt et relance de services. Ne modifie jamais leur type de démarrage.</summary>
public interface IServiceController
{
    ServiceRunState GetState(string service);

    /// <summary>Demande l'arrêt et attend qu'il soit effectif.</summary>
    /// <exception cref="ServiceControlException">Refus ou délai dépassé.</exception>
    void Stop(string service, TimeSpan timeout);

    /// <summary>Relance le service s'il n'est pas en marche, après avoir attendu la fin d'un arrêt en cours.</summary>
    /// <exception cref="ServiceControlException">Refus ou délai dépassé.</exception>
    void EnsureRunning(string service, TimeSpan timeout);
}

public sealed class ServiceControlException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Droits de lecture et suppression malgré les autorisations NTFS, limités à la durée du <c>using</c>.</summary>
public interface IBackupPrivileges
{
    /// <exception cref="UnauthorizedAccessException">Le processus n'est pas administrateur.</exception>
    IDisposable Enable();
}

/// <summary>Liste fermée des outils Windows lancés : ni nom ni argument libre.</summary>
public enum SystemCommand
{
    /// <summary>powercfg.exe /hibernate on</summary>
    HibernationOn,

    /// <summary>powercfg.exe /hibernate off</summary>
    HibernationOff,

    /// <summary>dism.exe /AnalyzeComponentStore (lecture seule)</summary>
    AnalyzeComponentStore,

    /// <summary>dism.exe /StartComponentCleanup, sans /ResetBase</summary>
    CleanComponentStore,
}

public interface ISystemCommandRunner
{
    /// <summary>Lance l'outil depuis System32 et rend son code de sortie. L'annulation interrompt l'outil.</summary>
    /// <param name="onLine">Reçoit chaque ligne de sortie, avancement compris.</param>
    /// <exception cref="IOException">Lancement impossible.</exception>
    Task<int> RunAsync(SystemCommand command, Action<string>? onLine, CancellationToken cancellationToken);
}

public interface IHibernationProbe
{
    HibernationStatus Read();
}

public sealed record RestorePoint(long SequenceNumber, string Description, DateTimeOffset CreatedAt);

public interface IRestorePointStore
{
    /// <summary>Faux si la protection du système est désactivée ; <c>null</c> si indéterminé.</summary>
    bool? IsProtectionEnabled();

    /// <summary><c>null</c> si la liste est illisible.</summary>
    IReadOnlyList<RestorePoint>? List();

    /// <summary>Rend le code de Windows (0 = accepté, ce qui ne prouve pas qu'un point a été créé).</summary>
    /// <exception cref="IOException">Demande impossible.</exception>
    int Create(string description);
}
