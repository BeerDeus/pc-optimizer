using System.IO;

namespace PcOptimizer.App.Infrastructure;

/// <summary>
/// Une seule fenêtre par session Windows : deux instances pourraient agir en même temps sur les mêmes fichiers.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string DefaultName = "PcOptimizer.Interface";

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _wake;
    private RegisteredWaitHandle? _registration;

    private SingleInstance(Mutex? mutex, EventWaitHandle? wake, bool isOwnedByOther)
    {
        _mutex = mutex;
        _wake = wake;
        IsOwnedByOther = isOwnedByOther;
    }

    public bool IsOwnedByOther { get; }

    public static SingleInstance Acquire(string name = DefaultName)
    {
        try
        {
            // L'existence de l'objet suffit : personne n'attend ce mutex, il ne peut donc pas être « abandonné ».
            var mutex = new Mutex(initiallyOwned: false, $@"Local\{name}", out var isFirst);
            var wake = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Afficher");
            return new SingleInstance(mutex, wake, !isFirst);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            // L'autre instance tourne avec des droits plus élevés : elle existe, mais on ne peut pas la réveiller.
            return new SingleInstance(null, null, isOwnedByOther: true);
        }
    }

    /// <returns>Faux si l'autre instance ne peut pas être prévenue.</returns>
    public bool TryWakeOther() => _wake?.Set() ?? false;

    /// <summary>Appelle <paramref name="onWake"/>, sur un thread quelconque, à chaque nouveau lancement.</summary>
    public void Listen(Action onWake)
    {
        if (_wake is not null && _registration is null)
        {
            _registration = ThreadPool.RegisterWaitForSingleObject(
                _wake, (_, _) => onWake(), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _wake?.Dispose();
        _mutex?.Dispose();
    }
}
