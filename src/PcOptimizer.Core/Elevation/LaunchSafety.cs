namespace PcOptimizer.Core.Elevation;

/// <summary>Ce qui entoure le programme au moment de demander les droits administrateur.</summary>
public sealed record LaunchSurroundings
{
    public required string ExecutableName { get; init; }

    /// <summary>Fichiers placés à côté du .exe.</summary>
    public required IReadOnlyList<string> ExecutableFolderFiles { get; init; }

    /// <summary>Contenu des dossiers où .NET a extrait ses DLL, sous-dossiers compris.</summary>
    public required IReadOnlyList<string> ExtractionFolderEntries { get; init; }

    /// <summary>Noms des variables d'environnement propres à l'utilisateur, transmises au processus administrateur.</summary>
    public required IReadOnlyList<string> UserVariables { get; init; }
}

/// <summary>
/// .NET cherche chaque DLL de Windows d'abord à côté du .exe et dans son dossier d'extraction, par chemin complet, avant
/// System32. Ces deux dossiers sont modifiables sans droits : une DLL piégée y serait chargée en administrateur.
/// Contrôle fait par l'application juste avant la fenêtre UAC.
/// </summary>
public static class LaunchSafety
{
    /// <summary>À afficher si <see cref="IElevatedClient.IsElevated"/> est vrai au démarrage de l'application.</summary>
    public const string RunningElevatedWarning =
        "PC Optimizer a été lancé en administrateur. Ce n'est pas nécessaire : fermez-le et relancez-le normalement. "
        + "Il demandera l'accord de Windows seulement quand il en aura besoin.";

    /// <summary>Seules DLL extraites : celles de WPF, que le processus administrateur ne charge jamais.</summary>
    private const string ExtractedSuffix = "_cor3.dll";

    private static readonly string[] RuntimePrefixes = ["DOTNET_", "CORECLR_", "COMPlus_", "COR_"];

    /// <param name="isSystemLibrary">Vrai si System32 contient une DLL de ce nom, donné sans extension.</param>
    /// <returns>Raison de ne pas demander les droits, ou <c>null</c>.</returns>
    public static string? FindProblem(LaunchSurroundings surroundings, Func<string, bool> isSystemLibrary)
    {
        ArgumentNullException.ThrowIfNull(surroundings);
        ArgumentNullException.ThrowIfNull(isSystemLibrary);
        if (surroundings.ExtractionFolderEntries.FirstOrDefault(
            f => !f.EndsWith(ExtractedSuffix, StringComparison.OrdinalIgnoreCase)) is { } stranger)
        {
            return $"Un fichier inattendu (« {stranger} ») se trouve dans le dossier temporaire de PC Optimizer. Par sécurité, les droits "
                + "administrateur ne sont pas demandés. Fermez PC Optimizer, videz le dossier « .net » de vos fichiers temporaires, "
                + "puis analysez votre PC avec votre antivirus.";
        }

        if (surroundings.ExecutableFolderFiles.FirstOrDefault(f => IsPlanted(f, surroundings.ExecutableName, isSystemLibrary)) is { } planted)
        {
            return $"Le fichier « {planted} », placé à côté de PC Optimizer, peut changer le fonctionnement du programme. Par sécurité, les droits "
                + "administrateur ne sont pas demandés. Déplacez PC Optimizer seul dans un dossier vide, puis relancez-le.";
        }

        return surroundings.UserVariables.FirstOrDefault(IsRuntimeVariable) is { } variable
            ? $"Votre compte Windows définit la variable « {variable} », qui peut modifier le fonctionnement de PC Optimizer. Par sécurité, "
                + "les droits administrateur ne sont pas demandés. Supprimez cette variable, puis rouvrez votre session."
            : null;
    }

    private static bool IsPlanted(string file, string executableName, Func<string, bool> isSystemLibrary)
    {
        // « PCOptimizer.exe.local » demanderait à Windows de préférer les DLL de ce dossier.
        if (file.Equals(executableName + ".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Le .exe unique lit « PCOptimizer.runtimeconfig.dev.json » : ce réglage peut lui faire charger n'importe quelle DLL.
        var stem = Path.GetFileNameWithoutExtension(executableName) + ".";
        if (file.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // .NET essaie aussi le nom sans extension.
        var name = file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        return (name.Length < file.Length || !file.Contains('.', StringComparison.Ordinal)) && name.Length > 0 && isSystemLibrary(name);
    }

    private static bool IsRuntimeVariable(string name) =>
        RuntimePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}
