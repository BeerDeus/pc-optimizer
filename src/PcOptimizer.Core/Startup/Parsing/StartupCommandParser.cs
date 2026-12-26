using System.Text;

namespace PcOptimizer.Core.Startup.Parsing;

/// <summary>Ce que le parseur a besoin de savoir du PC, fourni par l'appelant pour rester testable partout.</summary>
public sealed record StartupCommandEnvironment
{
    /// <summary>Valeur d'une variable d'environnement, ou <c>null</c> si elle n'existe pas.</summary>
    public required Func<string, string?> GetVariable { get; init; }

    /// <summary>
    /// Vrai ou faux si l'existence du FICHIER a pu être vérifiée, sinon <c>null</c>.
    /// N'est jamais appelé pour un chemin réseau.
    /// </summary>
    public required Func<string, bool?> FileExists { get; init; }

    /// <summary>Dossiers où Windows cherche un programme donné sans emplacement (« ctfmon.exe »).</summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];
}

/// <param name="ExecutablePath">Programme lancé ; pour rundll32, la DLL. <c>null</c> si inconnu.</param>
/// <param name="TargetMissing"><c>null</c> si non vérifiable.</param>
/// <param name="Host">
/// Nom sans extension du programme générique de Windows (« cmd », « rundll32 »…) qui lance le vrai programme.
/// Son nom et son éditeur ne disent rien de ce qui démarre.
/// </param>
public sealed record StartupCommand(string? ExecutablePath, bool? TargetMissing, string? Host)
{
    public static StartupCommand Unknown { get; } = new(null, null, null);
}

/// <summary>Retrouve le programme désigné par une ligne de commande de démarrage. Ne lance et n'ouvre rien.</summary>
public static class StartupCommandParser
{
    private const string Rundll = "rundll32";

    /// <summary>Au-delà, ce ne sont plus des espaces dans un chemin mais des arguments.</summary>
    private const int MaxCandidates = 32;

    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        Rundll, "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "explorer", "regsvr32", "msiexec",
        "conhost", "java", "javaw", "python", "pythonw", "schtasks", "forfiles", "wt",
    };

    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".scr", ".pif", ".lnk", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".ps1",
        ".hta", ".msc", ".cpl", ".msi", ".jar",
    };

    /// <summary>Ligne de commande complète, telle que dans une clé Run.</summary>
    public static StartupCommand Parse(string? commandLine, StartupCommandEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var text = Expand(commandLine, environment.GetVariable).Trim();
        if (text.Length == 0)
        {
            return StartupCommand.Unknown;
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end < 0
                ? Resolve(text[1..], string.Empty, environment)
                : Resolve(text[1..end], text[(end + 1)..], environment);
        }

        var length = UnquotedProgramLength(text, environment);
        return Resolve(text[..length], text[length..], environment);
    }

    /// <summary>Programme et arguments déjà séparés (raccourci, tâche planifiée) : les espaces font partie du chemin.</summary>
    public static StartupCommand Parse(string? program, string? arguments, StartupCommandEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var text = Expand(program, environment.GetVariable).Trim().Trim('"');
        return text.Length == 0
            ? StartupCommand.Unknown
            : Resolve(text, Expand(arguments, environment.GetVariable), environment);
    }

    /// <summary>Remplace les « %VARIABLE% » connues ; laisse les autres telles quelles.</summary>
    public static string Expand(string? text, Func<string, string?> getVariable)
    {
        ArgumentNullException.ThrowIfNull(getVariable);
        if (string.IsNullOrEmpty(text) || !text.Contains('%', StringComparison.Ordinal))
        {
            return text ?? string.Empty;
        }

        var result = new StringBuilder(text.Length);
        var position = 0;
        while (position < text.Length)
        {
            var start = text.IndexOf('%', position);
            var end = start < 0 ? -1 : text.IndexOf('%', start + 1);
            if (end < 0)
            {
                break;
            }

            if (end > start + 1 && getVariable(text[(start + 1)..end]) is { } value)
            {
                result.Append(text, position, start - position).Append(value);
                position = end + 1;
            }
            else
            {
                // Le second « % » peut ouvrir la variable suivante.
                result.Append(text, position, end - position);
                position = end;
            }
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    /// <summary>Chemin réseau, qui ne doit pas être contacté.</summary>
    public static bool IsNetworkPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var text = path.Replace('/', '\\');
        if (!text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // « \\?\C:\… » est local ; « \\?\UNC\… » et toute autre forme sont traitées comme distantes.
        return !(text.StartsWith(@"\\?\", StringComparison.Ordinal) && HasDrive(text[4..]));
    }

    private static StartupCommand Resolve(string program, string arguments, StartupCommandEnvironment environment)
    {
        var host = HostOf(program);
        if (host == Rundll)
        {
            var library = Locate(RundllLibrary(arguments), ".dll", environment);
            return new StartupCommand(library.Path, !library.Exists, host);
        }

        var (path, exists) = Locate(program, ".exe", environment);
        // Le programme générique existe toujours : cela ne dit pas si le script qu'il lance existe encore.
        return new StartupCommand(path, host is not null && exists == true ? null : !exists, host);
    }

    /// <summary>
    /// Sans guillemets, « C:\Program Files\App\app.exe /x » est ambigu. Comme Windows, on essaie chaque espace
    /// de gauche à droite et on retient le premier fichier existant ; à défaut, la première extension de programme.
    /// </summary>
    private static int UnquotedProgramLength(string text, StartupCommandEnvironment environment)
    {
        var quote = text.IndexOf('"', StringComparison.Ordinal);
        var limit = quote < 0 ? text.Length : text[..quote].TrimEnd().Length;
        var candidates = new List<int>();
        for (var i = 1; i < limit && candidates.Count < MaxCandidates - 1; i++)
        {
            if (char.IsWhiteSpace(text[i]) && !char.IsWhiteSpace(text[i - 1]))
            {
                candidates.Add(i);
            }
        }

        candidates.Add(limit);
        foreach (var length in candidates)
        {
            if (Locate(text[..length], ".exe", environment).Exists == true)
            {
                return length;
            }
        }

        foreach (var length in candidates)
        {
            if (ProgramExtensions.Contains(ExtensionOf(text[..length])))
            {
                return length;
            }
        }

        if (!HasDrive(text) && !IsNetworkPath(text))
        {
            return candidates[0];
        }

        // Emplacement sans extension connue : tout ce qui précède le premier argument reconnaissable.
        foreach (var length in candidates)
        {
            var next = text[length..].TrimStart();
            if (next.Length > 0 && next[0] is '-' or '/')
            {
                return length;
            }
        }

        return limit;
    }

    private static (string? Path, bool? Exists) Locate(
        string program, string defaultExtension, StartupCommandEnvironment environment)
    {
        var text = program.Trim();
        if (text.Length == 0)
        {
            return (null, null);
        }

        if (IsNetworkPath(text))
        {
            return (text, null);
        }

        if (HasDrive(text) || text.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            var (path, exists) = Probe(text, defaultExtension, environment);
            // Une variable inconnue est restée dans le chemin : son absence du disque ne prouve rien.
            return exists == false && text.Contains('%', StringComparison.Ordinal) ? (path, null) : (path, exists);
        }

        if (text.IndexOfAny(['\\', '/', ':', '%']) >= 0)
        {
            // Emplacement relatif : dépend du dossier de travail, inconnu ici.
            return (null, null);
        }

        foreach (var directory in environment.SearchDirectories)
        {
            var (path, exists) = Probe(directory.TrimEnd('\\') + '\\' + text, defaultExtension, environment);
            if (exists == true)
            {
                return (path, true);
            }
        }

        // Windows cherche aussi ailleurs (PATH, App Paths) : introuvable ici ne veut pas dire absent.
        return (null, null);
    }

    private static (string Path, bool? Exists) Probe(
        string path, string defaultExtension, StartupCommandEnvironment environment)
    {
        var exists = environment.FileExists(path);
        if (exists == true || ProgramExtensions.Contains(ExtensionOf(path)))
        {
            return (path, exists);
        }

        return environment.FileExists(path + defaultExtension) switch
        {
            true => (path + defaultExtension, true),
            false => (path, exists),
            null => (path, null),
        };
    }

    /// <summary>« "C:\a b\x.dll",Entree » ou « C:\a b\x.dll,Entree args » → la DLL.</summary>
    private static string RundllLibrary(string arguments)
    {
        var text = arguments.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            text = end < 0 ? text[1..] : text[1..end];
            var inner = text.LastIndexOf(',');
            return inner >= 0 && ExtensionOf(text[..inner]).Length > 0 ? text[..inner] : text;
        }

        var comma = text.IndexOf(',', StringComparison.Ordinal);
        if (comma >= 0)
        {
            return text[..comma];
        }

        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? text : text[..space];
    }

    private static string? HostOf(string program)
    {
        var name = program.Trim();
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return Hosts.Contains(name) ? name.ToLowerInvariant() : null;
    }

    private static bool HasDrive(string text) =>
        text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] is '\\' or '/';

    private static string ExtensionOf(string path)
    {
        var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot < 0 ? string.Empty : name[dot..];
    }
}
