using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Scanning;

/// <summary>Textes affichés par l'écran « Espace disque ».</summary>
public static class ScanTexts
{
    public const string ReadOnlyNotice = "Lecture seule : rien n'est modifié.";

    public const string LargestFoldersHelp =
        "Un dossier dont presque tout le contenu tient dans un seul sous-dossier n'est pas listé : c'est ce sous-dossier qui l'est.";

    public const string OldFilesHelp =
        "Critère : la date de dernière modification. La date de dernière ouverture n'est pas utilisée, car Windows ne la tient "
        + "pas toujours à jour. Un fichier ancien peut rester utile : une photo, par exemple, n'est presque jamais modifiée.";

    public const string DuplicatesWarning =
        "Des doublons peuvent être voulus : une sauvegarde, ou un fichier qu'un programme attend à deux endroits. "
        + "PC Optimizer les montre sans rien supprimer. Vérifiez chaque emplacement avant de décider.";

    public const string OthersTile = "Autres";

    public const string OwnFilesTile = "Fichiers de ce dossier";

    /// <summary>
    /// Explique l'écart entre le total analysé et l'espace occupé selon Windows ; <c>null</c> si ce dernier est inconnu.
    /// </summary>
    public static string? DescribeGap(ScanResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.VolumeUsedBytes is not { } used)
        {
            return null;
        }

        var gap = used - result.TotalSizeOnDisk;
        if (gap < 0)
        {
            return $"Le total analysé dépasse de {Format.Size(-gap)} l'espace occupé indiqué par Windows : "
                + "des fichiers ont pu changer pendant l'analyse.";
        }

        var unread = (result.DeniedFolders, result.UnreadableFolders) switch
        {
            (0, 0) => string.Empty,
            (var denied, 0) => $" {Folders(denied)} sans autorisation de lecture.",
            (0, var unreadable) => $" {Folders(unreadable)} illisible{Plural(unreadable)}.",
            var (denied, unreadable) =>
                $" {Folders(denied)} sans autorisation de lecture, {Folders(unreadable)} illisible{Plural(unreadable)}.",
        };
        return $"{Format.Size(gap)} occupés ne sont pas détaillés ici.{unread} "
            + "Windows y range aussi ses points de restauration et l'index interne du disque.";
    }

    private static string Folders(int count) => $"{Format.Count(count)} dossier{Plural(count)}";

    private static string Plural(int count) => count > 1 ? "s" : string.Empty;
}
