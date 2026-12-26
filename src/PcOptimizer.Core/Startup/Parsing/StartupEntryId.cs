using System.Diagnostics.CodeAnalysis;

namespace PcOptimizer.Core.Startup.Parsing;

/// <summary>Identifiant « source|nom » : le nom est celui du registre, du fichier ou de la tâche, jamais le nom affiché.</summary>
public static class StartupEntryId
{
    private static readonly Dictionary<string, StartupSource> Sources =
        Enum.GetValues<StartupSource>().ToDictionary(s => s.ToString(), StringComparer.Ordinal);

    public static string Create(StartupSource source, string name) => $"{source}|{name}";

    public static bool TryParse(string? id, out StartupSource source, [NotNullWhen(true)] out string? name)
    {
        source = default;
        name = null;
        // Seule la première barre sépare : un nom de valeur de registre peut en contenir.
        var separator = id?.IndexOf('|', StringComparison.Ordinal) ?? -1;
        if (separator < 0 || separator == id!.Length - 1 || !Sources.TryGetValue(id[..separator], out source))
        {
            return false;
        }

        name = id[(separator + 1)..];
        return true;
    }

    /// <summary>Vrai si l'entrée est commune à la machine : sa modification demande les droits administrateur.</summary>
    public static bool IsMachineWide(StartupSource source) => source
        is StartupSource.RegistryMachine
        or StartupSource.RegistryMachine32
        or StartupSource.FolderMachine
        or StartupSource.ScheduledTask;
}
