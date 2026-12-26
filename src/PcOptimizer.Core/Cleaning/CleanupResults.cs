using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Cleaning;

public enum SkipReason
{
    InUse,
    Denied,
    Link,
    Online,

    /// <summary>L'élément n'est plus celui qui avait été listé.</summary>
    Changed,

    /// <summary>Refusé par la liste noire.</summary>
    Protected,

    /// <summary>L'emplacement réel du dossier n'est pas celui attendu (déplacé par un lien).</summary>
    Relocated,
    Unreadable,
}

public static class SkipReasons
{
    public static string Describe(SkipReason reason) => reason switch
    {
        SkipReason.InUse => "Utilisé par un programme ouvert : laissé en place.",
        SkipReason.Denied => "Accès refusé par Windows : laissé en place.",
        SkipReason.Link => "Raccourci vers un autre emplacement : laissé en place par sécurité.",
        SkipReason.Online => "Fichier disponible seulement en ligne : jamais ouvert.",
        SkipReason.Changed => "Modifié pendant le nettoyage : laissé en place par sécurité.",
        SkipReason.Protected => "Protégé par PC Optimizer : laissé en place.",
        SkipReason.Relocated => "Ce dossier a été déplacé vers un autre emplacement : laissé en place par sécurité.",
        SkipReason.Unreadable => "Illisible : laissé en place.",
        _ => "Laissé en place.",
    };

    /// <summary>Une ligne par raison : un détail fichier par fichier serait illisible.</summary>
    public static IReadOnlyList<ActionIssue> ToIssues(string category, IReadOnlyDictionary<SkipReason, int> skipped) =>
    [
        .. skipped.Where(s => s.Value > 0).OrderByDescending(s => s.Value).Select(s => new ActionIssue(
            $"{category} : {Format.Count(s.Value)} élément{(s.Value > 1 ? "s" : string.Empty)}", Describe(s.Key))),
    ];
}

/// <summary>Avancement du moteur : fichiers traités, octets correspondants, élément en cours.</summary>
public readonly record struct CleanupStep(int Files, long Bytes, string CurrentPath);

/// <summary>Résultat d'une mesure. Rien n'a été modifié.</summary>
public sealed record CleanupMeasure
{
    /// <summary>Espace qui serait réellement libéré.</summary>
    public long Bytes { get; init; }

    public int Files { get; init; }

    /// <summary>Du plus gros au plus petit.</summary>
    public IReadOnlyList<CleanupItem> LargestItems { get; init; } = [];

    public IReadOnlyDictionary<SkipReason, int> Skipped { get; init; } = new Dictionary<SkipReason, int>();

    /// <summary>Vrai si Windows a refusé la lecture d'une partie : la taille est alors incomplète.</summary>
    public bool IsIncomplete => Skipped.ContainsKey(SkipReason.Denied) || Skipped.ContainsKey(SkipReason.Unreadable);
}

/// <summary>Résultat d'un nettoyage réel.</summary>
public sealed record CleanupRun
{
    /// <summary>Somme des fichiers effectivement supprimés, lue sur leur handle.</summary>
    public long FreedBytes { get; init; }

    public int DeletedFiles { get; init; }

    public int DeletedFolders { get; init; }

    public IReadOnlyDictionary<SkipReason, int> Skipped { get; init; } = new Dictionary<SkipReason, int>();

    public bool IsCancelled { get; init; }

    /// <summary>
    /// Résultat de la nouvelle mesure faite après coup : <c>true</c> s'il ne reste que les éléments ignorés,
    /// <c>null</c> si elle n'a pas pu être faite.
    /// </summary>
    public bool? IsVerified { get; init; }

    public int SkippedCount => Skipped.Values.Sum();
}
