using System.IO;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>Coupure de courant simulée. Volontairement pas une IOException : le moteur ne doit pas pouvoir la rattraper.</summary>
internal sealed class CrashException() : Exception("Coupure simulée");

internal enum CrashKind
{
    /// <summary>L'opération n'a pas eu lieu.</summary>
    Before,

    /// <summary>L'opération s'est arrêtée au milieu : ligne de journal tronquée, fichier à moitié écrit.</summary>
    Torn,

    /// <summary>L'opération est faite, mais le programme n'en a rien su.</summary>
    After,
}

/// <summary>Compte toutes les écritures (journal compris) et coupe à celle demandée.</summary>
internal sealed class FaultInjector
{
    public int Count { get; private set; }

    public int CrashAt { get; init; } = -1;

    public CrashKind Kind { get; init; }

    public bool Dead { get; private set; }

    public List<string> Log { get; } = [];

    /// <summary>Appelé avant chaque écriture : peut lever une panne ordinaire, annuler, ou modifier des fichiers.</summary>
    public Action<int, string>? Before { get; set; }

    public Action<int, string>? AfterEffect { get; set; }

    /// <summary>Après la coupure, même une lecture est impossible : le processus n'existe plus.</summary>
    public void Read()
    {
        if (Dead)
        {
            throw new CrashException();
        }
    }

    public void Write(string name, Action effect, Action? torn = null)
    {
        Read();
        Count++;
        var operation = Count;
        Log.Add(name);
        Before?.Invoke(operation, name);
        if (operation == CrashAt && Kind != CrashKind.After)
        {
            if (Kind == CrashKind.Torn)
            {
                torn?.Invoke();
            }

            Dead = true;
            throw new CrashException();
        }

        effect();
        AfterEffect?.Invoke(operation, name);
        if (operation == CrashAt)
        {
            Dead = true;
            throw new CrashException();
        }
    }
}
