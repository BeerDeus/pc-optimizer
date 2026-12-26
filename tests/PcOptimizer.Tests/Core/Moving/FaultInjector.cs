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

    /// <summary>Appelé une fois, au moment de la coupure : le cache des disques est perdu.</summary>
    public Action? PowerLost { get; set; }

    /// <summary>Coupe maintenant, depuis un rappel.</summary>
    public void Kill()
    {
        Dead = true;
        PowerLost?.Invoke();
        throw new CrashException();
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

            Kill();
        }

        effect();
        AfterEffect?.Invoke(operation, name);
        if (operation == CrashAt)
        {
            Kill();
        }
    }
}

/// <summary>
/// Quelles écritures interrompre. Sous Linux et macOS (tâche « exhaustive » de la CI) : toutes. Sous Windows, où chaque
/// scénario coûte bien plus cher : la première de chaque type d'étape, et la toute dernière. La logique exécutée est la
/// même, et le vrai système de fichiers Windows a sa propre version exhaustive dans WindowsMoveServiceTests.
/// </summary>
internal static class FaultSampling
{
    public static bool IsExhaustive { get; } = !OperatingSystem.IsWindows();

    /// <summary>
    /// « Avant l'écriture n » laisse le même disque que « après l'écriture n-1 » : l'échantillon s'en passe.
    /// </summary>
    public static IReadOnlyList<CrashKind> Kinds { get; } =
        IsExhaustive ? [CrashKind.Before, CrashKind.Torn, CrashKind.After] : [CrashKind.Torn, CrashKind.After];

    /// <summary>Doubles coupures : « après » équivaut à « avant » la suivante, donc deux types suffisent partout.</summary>
    public static IReadOnlyList<CrashKind> DoubleKinds { get; } = IsExhaustive ? [CrashKind.Before, CrashKind.Torn] : [CrashKind.Torn];

    public static IReadOnlyList<int> Operations(IReadOnlyList<string> log, int first = 1) =>
        IsExhaustive ? [.. Enumerable.Range(first, log.Count - first + 1)] : OnePerKind(log, first);

    public static IReadOnlyList<int> OnePerKind(IReadOnlyList<string> log, int first = 1)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. Enumerable.Range(first, log.Count - first + 1).Where(n => seen.Add(KindOf(log[n - 1])) || n == log.Count)];
    }

    /// <summary>Nom de l'événement du journal, ou action et type d'emplacement (disque, dossier temporaire, original mis de côté).</summary>
    public static string KindOf(string operation)
    {
        if (operation.StartsWith("journal ", StringComparison.Ordinal))
        {
            return operation;
        }

        var drive = operation.IndexOf(@":\", StringComparison.Ordinal);
        var place = operation.Contains(".partiel", StringComparison.Ordinal) ? "partiel"
            : operation.Contains(".pcopt-original", StringComparison.Ordinal) ? "de côté"
            : string.Empty;
        return drive < 1 ? operation : $"{operation[..drive]} {place} {(operation.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? "fichier" : string.Empty)}";
    }
}
