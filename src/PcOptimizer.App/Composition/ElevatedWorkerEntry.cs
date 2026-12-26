namespace PcOptimizer.App.Composition;

/// <summary>Point d'entrée du processus administrateur. Aucun type WPF ne doit être référencé ici.</summary>
internal static class ElevatedWorkerEntry
{
    internal const string Argument = "--worker-elevated";

    /// <returns>Code de sortie du processus.</returns>
    internal static int Run(string[] args) =>
        throw new NotSupportedException($"Processus administrateur absent de cette version ({args.Length} arguments).");
}
