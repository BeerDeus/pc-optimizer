namespace PcOptimizer.Core.Startup.Parsing;

/// <summary>Noms lisibles pour une personne non technique, sans rien inventer.</summary>
public static class StartupNaming
{
    /// <summary>
    /// Nom affiché : la description que le programme donne de lui-même, sinon le nom d'origine de l'entrée.
    /// </summary>
    public static string Choose(string fallback, string? fileDescription, string? productName, StartupCommand command)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(command);
        if (command.Host is not null || IsSharedUpdater(command.ExecutablePath))
        {
            // « Interpréteur de commandes Windows » ou « Update » ne dirait rien du programme lancé.
            return fallback;
        }

        return Clean(fileDescription) ?? Clean(productName) ?? fallback;
    }

    /// <summary>Texte sur une ligne, sans caractère de contrôle, ou <c>null</c> s'il est vide.</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var words = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : string.Join(' ', words);
    }

    /// <summary>« Éditeur.App_1.2.3.0_x64__abcdef » → « Éditeur.App_abcdef », ou <c>null</c> si la forme est inattendue.</summary>
    public static string? PackageFamily(string packageFullName)
    {
        ArgumentNullException.ThrowIfNull(packageFullName);
        var parts = packageFullName.Split('_');
        return parts.Length == 5 && parts[0].Length > 0 && parts[4].Length > 0 ? $"{parts[0]}_{parts[4]}" : null;
    }

    /// <summary>« Éditeur.App_abcdef » → « App », quand Windows ne donne pas de nom traduit.</summary>
    public static string PackageFallback(string packageFamily)
    {
        ArgumentNullException.ThrowIfNull(packageFamily);
        var separator = packageFamily.LastIndexOf('_');
        var name = separator > 0 ? packageFamily[..separator] : packageFamily;
        var dot = name.LastIndexOf('.');
        return dot >= 0 && dot < name.Length - 1 ? name[(dot + 1)..] : name;
    }

    /// <summary>Lanceur « Update.exe » commun à de nombreuses applications (Squirrel).</summary>
    private static bool IsSharedUpdater(string? path) =>
        path is not null && path.EndsWith(@"\Update.exe", StringComparison.OrdinalIgnoreCase);
}
