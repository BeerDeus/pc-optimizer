using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Raisons d'interdire le déplacement d'un dossier Windows, à partir de la liste lue sur le PC.</summary>
internal static class KnownFolderRules
{
    public static IReadOnlyList<KnownFolder> Annotate(
        IReadOnlyList<KnownFolder> folders, IOneDriveDetector oneDrive, IPathGuard guard) =>
        [.. folders.Select(f => f with { BlockedReason = f.BlockedReason ?? BlockReason(f, folders, oneDrive, guard) })];

    private static string? BlockReason(
        KnownFolder folder, IReadOnlyList<KnownFolder> all, IOneDriveDetector oneDrive, IPathGuard guard)
    {
        if (folder.IsOneDriveRedirected || oneDrive.FindOneDriveRoot(folder.CurrentPath) is not null)
        {
            return "Ce dossier est synchronisé par OneDrive. Le déplacer casserait la synchronisation : utilisez les réglages de OneDrive.";
        }

        if (!WindowsPath.TryNormalize(folder.CurrentPath, out var path))
        {
            return "L'emplacement de ce dossier n'est pas pris en charge (réseau, par exemple).";
        }

        if (Overlapping(path, all.Where(f => f.Id != folder.Id)) is { } other)
        {
            return $"Ce dossier et le dossier Windows « {other.DisplayName} » sont l'un dans l'autre : les déplacer séparément les abîmerait.";
        }

        var verdict = guard.CheckMoveSource(path);
        return verdict.IsAllowed ? null : verdict.Message;
    }

    /// <summary>Premier dossier connu égal à ce chemin, dedans, ou autour.</summary>
    public static KnownFolder? Overlapping(string path, IEnumerable<KnownFolder> folders) =>
        folders.FirstOrDefault(f => WindowsPath.TryNormalize(f.CurrentPath, out var other)
            && (WindowsPath.IsSameOrUnder(path, other) || WindowsPath.IsStrictlyUnder(other, path)));

    /// <summary>Premier dossier connu égal à ce chemin ou contenu dedans.</summary>
    public static KnownFolder? Contained(string path, IEnumerable<KnownFolder> folders) =>
        folders.FirstOrDefault(f => WindowsPath.TryNormalize(f.CurrentPath, out var other) && WindowsPath.IsSameOrUnder(other, path));
}
