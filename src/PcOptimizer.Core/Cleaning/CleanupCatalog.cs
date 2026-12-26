using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Cleaning;

/// <summary>Les huit catégories, dans l'ordre d'affichage. Codées en dur, invariants couverts par les tests.</summary>
public static class CleanupCatalog
{
    public static IReadOnlyList<CleanupCategory> All { get; } =
    [
        new()
        {
            Id = CleanupCategoryId.UserTemp,
            Name = "Fichiers temporaires",
            Explanation = "Restes laissés par vos programmes, ni créés ni modifiés depuis plus de 7 jours. "
                + "Ceux qui servent encore sont laissés en place. Leur suppression est définitive.",
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Irreversible,
            Recommended = true,
        },
        new()
        {
            Id = CleanupCategoryId.WindowsTemp,
            Name = "Fichiers temporaires de Windows",
            Explanation = "Restes laissés par Windows et les installations, ni créés ni modifiés depuis plus de 7 jours. "
                + "Leur suppression est définitive.",
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Irreversible,
            RequiresElevation = true,
            Recommended = true,
        },
        new()
        {
            Id = CleanupCategoryId.BrowserCache,
            Name = "Cache des navigateurs",
            Explanation = "Copies de pages et d'images gardées pour aller plus vite. Elles se recréent toutes seules ; "
                + "les sites s'ouvriront un peu moins vite la première fois. "
                + "Vos mots de passe, favoris, historique et connexions ne sont pas touchés.",
            Risk = RiskLevel.None,
            Reversibility = Reversibility.Regenerated,
            SelectedByDefault = true,
            Recommended = true,
        },
        new()
        {
            Id = CleanupCategoryId.Thumbnails,
            Name = "Miniatures",
            Explanation = "Petits aperçus de vos images et vidéos dans l'Explorateur. Windows les recrée quand vous ouvrez un dossier. "
                + "Vos images et vidéos ne sont pas touchées.",
            Risk = RiskLevel.None,
            Reversibility = Reversibility.Regenerated,
            SelectedByDefault = true,
            Recommended = true,
        },
        new()
        {
            Id = CleanupCategoryId.WindowsUpdateCache,
            Name = "Téléchargements de Windows Update",
            Explanation = "Fichiers d'installation des mises à jour. Windows les retélécharge s'il en a encore besoin. "
                + "Le service de mise à jour est mis en pause pendant le nettoyage, puis remis comme avant.",
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Regenerated,
            RequiresElevation = true,
            SuggestRestorePoint = true,
        },
        new()
        {
            Id = CleanupCategoryId.RecycleBin,
            Name = "Corbeille",
            Explanation = "Fichiers que vous avez déjà supprimés, sur tous les disques internes. "
                + "Une fois la Corbeille vidée, ils ne peuvent plus être restaurés : regardez son contenu avant.",
            Risk = RiskLevel.Medium,
            Reversibility = Reversibility.Irreversible,
        },
        new()
        {
            Id = CleanupCategoryId.WindowsOld,
            Name = "Ancienne version de Windows",
            Explanation = "Copie de votre ancien Windows (dossier Windows.old), gardée après une mise à niveau. "
                + "Sans elle, vous ne pourrez plus revenir à la version précédente. "
                + "Elle peut contenir d'anciens fichiers personnels dans Windows.old\\Users : vérifiez avant de la supprimer.",
            Risk = RiskLevel.High,
            Reversibility = Reversibility.Irreversible,
            RequiresElevation = true,
            SuggestRestorePoint = true,
        },
        new()
        {
            Id = CleanupCategoryId.ComponentStore,
            Name = "Anciennes mises à jour de Windows",
            Explanation = "Versions remplacées de fichiers de Windows, nettoyées par l'outil officiel de Windows. "
                + "Les mises à jour concernées ne pourront plus être désinstallées. Cela peut durer plus de dix minutes.",
            Risk = RiskLevel.Medium,
            Reversibility = Reversibility.Irreversible,
            RequiresElevation = true,
            SuggestRestorePoint = true,
        },
    ];

    public static CleanupCategory Get(CleanupCategoryId id) =>
        All.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Catégorie inconnue.");
}
