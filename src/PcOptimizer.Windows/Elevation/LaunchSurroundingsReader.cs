using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Windows.Elevation;

/// <summary>Lit ce qui entoure le .exe avant une demande de droits administrateur. Lecture seule.</summary>
internal static class LaunchSurroundingsReader
{
    /// <summary>Dossiers où .NET cherche les DLL natives : celui du .exe et celui d'extraction.</summary>
    private const string SearchDirectories = "NATIVE_DLL_SEARCH_DIRECTORIES";

    /// <returns>Raison de ne pas demander les droits, ou <c>null</c>.</returns>
    public static string? FindProblem()
    {
        if (Environment.ProcessPath is not { } executable)
        {
            return "L'emplacement de PC Optimizer n'a pas pu être lu. Par sécurité, les droits administrateur ne sont pas demandés.";
        }

        try
        {
            var surroundings = Read(executable, (AppContext.GetData(SearchDirectories) as string)?.Split(';') ?? [], UserVariables());
            return LaunchSafety.FindProblem(surroundings, name => NativeLibraryHardening.FindSystemLibrary(name) is not null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return "Le dossier de PC Optimizer n'a pas pu être vérifié. Par sécurité, les droits administrateur ne sont pas demandés. " + e.Message;
        }
    }

    internal static LaunchSurroundings Read(string executable, IEnumerable<string> searchDirectories, IReadOnlyList<string> userVariables)
    {
        var folder = Path.GetDirectoryName(executable)!;
        return new()
        {
            ExecutableName = Path.GetFileName(executable),
            
            // Windows accepte aussi un DOSSIER « .exe.local » ; les autres dossiers voisins sont sans effet.
            ExecutableFolderFiles =
            [
                .. Directory.EnumerateFiles(folder)
                    .Concat(Directory.EnumerateDirectories(folder, Path.GetFileName(executable) + ".local"))
                    .Select(f => Path.GetFileName(f)),
            ],
            ExtractionFolderEntries =
            [
                .. searchDirectories
                    .Where(d => d.Length > 0 && !IsSameFolder(d, folder) && Directory.Exists(d))
                    .SelectMany(Directory.EnumerateFileSystemEntries)
                    .Select(f => Path.GetFileName(f)),
            ],
            UserVariables = userVariables,
        };
    }

    /// <summary>Variables que Windows ajoute à tout processus de cet utilisateur, élevé compris.</summary>
    private static List<string> UserVariables()
    {
        var names = new List<string>();
        foreach (var root in new[] { "Environment", "Volatile Environment" })
        {
            using var key = Registry.CurrentUser.OpenSubKey(root);
            if (key is null)
            {
                continue;
            }

            names.AddRange(key.GetValueNames());
            foreach (var child in key.GetSubKeyNames())
            {
                using var session = key.OpenSubKey(child);
                names.AddRange(session?.GetValueNames() ?? []);
            }
        }

        return names;
    }

    private static bool IsSameFolder(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);
}
