using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Cleaning;

/// <summary>Supprime C:\Windows.old, après avoir vérifié que ses fichiers personnels ont été annoncés à l'utilisateur.</summary>
public sealed class WindowsOldCleaner(
    CleanupEngine engine, ICleanupFileSystem files, ISystemLocationsProvider locations, IBackupPrivileges privileges)
{
    private string Root => locations.Get().SystemDrive.TrimEnd('\\') + @"\Windows.old";

    public CategoryMeasurement Measure(Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        if (files.Find(Root) is null)
        {
            return new() { Bytes = 0, Files = 0, PersonalFileCount = 0, PersonalFileBytes = 0 };
        }

        using (privileges.Enable())
        {
            var measure = CategoryMeasurements.From(
                engine.Measure(CleanupCategoryId.WindowsOld, null, progress, cancellationToken));
            var personal = PersonalFiles.Find(files, Root + @"\Users", cancellationToken);
            return measure with
            {
                PersonalFileCount = personal?.Count,
                PersonalFileBytes = personal?.Bytes,
                Note = measure.Note ?? Describe(personal?.Count, personal?.Bytes),
            };
        }
    }

    public ElevatedResponse Clean(int? acknowledged, Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        if (files.Find(Root) is null)
        {
            return new() { Status = ElevatedStatus.Succeeded, FreedBytes = 0, IsVerified = true };
        }

        using (privileges.Enable())
        {
            if (PersonalFiles.Find(files, Root + @"\Users", cancellationToken) is not { } personal)
            {
                return Refuse("Les anciens dossiers personnels de Windows.old n'ont pas pu être lus en entier. "
                    + "Par sécurité, rien n'a été supprimé.");
            }

            if (acknowledged is not { } announced || personal.Count > announced)
            {
                return Refuse($"Non annoncé avant votre accord : {Files(personal.Count)} dans Windows.old "
                    + $"({Format.Size(personal.Bytes)}). Rien n'a été supprimé : relancez l'analyse.");
            }

            var response = CategoryMeasurements.ToResponse(
                CleanupCategoryId.WindowsOld, engine.Clean(CleanupCategoryId.WindowsOld, null, progress, cancellationToken));
            return response.Status == ElevatedStatus.Cancelled
                ? response with { Message = "Windows.old a été supprimé en partie : le retour à l'ancienne version n'est plus possible." }
                : response;
        }
    }

    /// <summary>Phrase affichée avant toute confirmation.</summary>
    public static string Describe(int? count, long? bytes) => count switch
    {
        null => "Les anciens dossiers personnels de Windows.old n'ont pas pu être lus en entier.",
        0 => "Aucun ancien document trouvé dans Windows.old\\Users.",
        { } found => $"Windows.old\\Users contient {Files(found)} ({Format.Size(bytes)}). "
            + "Copiez ceux que vous voulez garder avant de continuer.",
    };

    private static string Files(int count) =>
        count > 1 ? Format.Count(count) + " anciens fichiers personnels" : "1 ancien fichier personnel";

    private static ElevatedResponse Refuse(string message) => new() { Status = ElevatedStatus.Failed, Message = message };
}

/// <summary>Compte les documents d'anciens profils, sans les réglages de programmes ni les éléments créés par Windows.</summary>
internal static class PersonalFiles
{
    private static readonly HashSet<string> TechnicalFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "Application Data", "Local Settings", "IntelGraphicsProfiles", "MicrosoftEdgeBackups",
    };

    private static readonly HashSet<string> TechnicalProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Default", "Default User", "All Users",
    };

    /// <returns><c>null</c> si une partie est illisible : on ne peut alors rien affirmer.</returns>
    public static (int Count, long Bytes)? Find(ICleanupFileSystem files, string users, CancellationToken cancellationToken)
    {
        var count = 0;
        long bytes = 0;
        try
        {
            if (files.Find(users) is not { IsDirectory: true, IsLink: false })
            {
                return (0, 0);
            }

            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((users, 0));
            while (pending.TryPop(out var folder))
            {
                foreach (var entry in files.List(folder.Path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.IsLink || entry.IsCloudOnly)
                    {
                        continue;
                    }

                    if (!entry.IsDirectory)
                    {
                        if (IsPersonal(entry.Name))
                        {
                            count++;
                            bytes += entry.Size;
                        }
                    }
                    else if (!(folder.Depth == 0 && TechnicalProfiles.Contains(entry.Name))
                        && !(folder.Depth == 1 && TechnicalFolders.Contains(entry.Name)))
                    {
                        pending.Push((folder.Path + '\\' + entry.Name, folder.Depth + 1));
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return (count, bytes);
    }

    private static bool IsPersonal(string name) =>
        !name.StartsWith("ntuser", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
}
