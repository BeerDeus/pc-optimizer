using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics.Rules;

namespace PcOptimizer.Core.Diagnostics;

/// <summary>Une des actions « À faire en priorité » de l'accueil.</summary>
public sealed record PriorityAction
{
    /// <summary>Identifiant stable, repris de la cause quand il y en a une.</summary>
    public required string Id { get; init; }

    /// <summary>À l'infinitif : « Libérer de la place sur C: ».</summary>
    public required string Title { get; init; }

    public required string Sentence { get; init; }

    /// <summary>Espace récupérable estimé ; <c>null</c> si ce n'est pas mesuré ou si le gain n'est pas de l'espace.</summary>
    public long? EstimatedGainBytes { get; init; }

    /// <summary>
    /// Phrase affichable telle quelle. « Gain estimé » est réservé à un nombre d'octets mesuré : ailleurs, c'est une
    /// possibilité (« Peut rendre le PC plus rapide »), ou <c>null</c> si l'on ne peut rien annoncer.
    /// </summary>
    public required string? GainText { get; init; }

    public required SuggestedScreen Screen { get; init; }
}

/// <summary>Choisit au plus trois actions pour l'accueil. Un PC sain peut très bien n'en avoir aucune.</summary>
public static class PriorityActions
{
    public const int Maximum = 3;

    public const string CleanupId = "action.cleanup";
    public const string MoveId = "action.move";

    public const string GainToMeasure = "Gain à mesurer";
    public const string FasterPc = "Peut rendre le PC plus rapide";

    /// <summary>En dessous, proposer un nettoyage serait du bruit.</summary>
    public const long WorthwhileCleanupBytes = 500L * 1024 * 1024;

    /// <summary>Place libre minimale sur un autre disque pour proposer d'y déplacer des dossiers.</summary>
    public const long WorthwhileMoveFreeBytes = 50L * 1024 * 1024 * 1024;

    public static IReadOnlyList<PriorityAction> Build(
        Verdict verdict,
        DiagnosticSnapshot snapshot,
        IReadOnlyList<CategoryAnalysis>? cleanup = null)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(snapshot);

        var gain = MeasuredGain(cleanup);
        var actions = verdict.Findings
            .Where(f => f.Impact <= Impact.Medium)
            .SelectMany(f => FromFinding(f, snapshot, gain))
            .ToList();

        if (gain >= WorthwhileCleanupBytes
            && !Facts.IsSystemStorageFailing(snapshot)
            && actions.All(a => a.Screen != SuggestedScreen.Cleanup))
        {
            actions.Add(Cleanup(snapshot, gain));
        }

        return [.. actions.DistinctBy(a => a.Title).Take(Maximum)];
    }

    /// <summary>Somme des seules catégories conseillées dont la taille est connue ; <c>null</c> si rien n'est mesuré.</summary>
    private static long? MeasuredGain(IReadOnlyList<CategoryAnalysis>? cleanup)
    {
        var sizes = cleanup?
            .Where(c => c.Availability == CategoryAvailability.Available
                && (c.Category.Recommended || c.Category.SelectedByDefault)
                && c.EstimatedBytes > 0)
            .Select(c => c.EstimatedBytes!.Value)
            .ToList();
        return sizes is { Count: > 0 } ? sizes.Sum() : null;
    }

    private static IEnumerable<PriorityAction> FromFinding(Finding finding, DiagnosticSnapshot snapshot, long? gain)
    {
        if (Is(FindingIds.DiskFailure))
        {
            yield return Simple("Sauvegarder vos fichiers maintenant", "Met vos fichiers à l'abri");
        }
        else if (Is(FindingIds.DiskWear))
        {
            yield return Simple("Garder une copie de vos fichiers importants", "Met vos fichiers à l'abri");
        }
        else if (Is(FindingIds.SystemOnHdd))
        {
            yield return Simple("Remplacer le disque dur par un SSD", FasterPc);
        }
        else if (Is(FindingIds.MemoryLow))
        {
            yield return Simple("Ajouter de la mémoire vive", FasterPc);
        }
        else if (Is(FindingIds.MemoryProgram) || Is(FindingIds.MemorySaturated))
        {
            yield return Simple("Fermer les programmes gourmands", FasterPc);
        }
        else if (Is(FindingIds.CpuHot) || Is(FindingIds.DiskHot))
        {
            yield return Simple("Aérer et dépoussiérer le PC", "Peut refroidir le PC");
        }
        else if (Is(FindingIds.CpuBusy))
        {
            yield return Simple("Surveiller le programme qui occupe le processeur", null);
        }
        else if (Is(FindingIds.StartupMany))
        {
            yield return Simple("Alléger le démarrage de Windows", "Peut raccourcir le démarrage");
        }
        else if (Is(FindingIds.RebootPending) || Is(FindingIds.LongUptime))
        {
            yield return Simple("Redémarrer le PC", null);
        }
        else if (Is(FindingIds.PowerSaver))
        {
            yield return Simple("Changer le mode d'alimentation", FasterPc);
        }
        else if (Is(FindingIds.Windows10Support))
        {
            yield return Simple("Préparer la suite de Windows 10", null);
        }
        else if (Is(FindingIds.SystemVolumeFull) && !Facts.IsSystemStorageFailing(snapshot))
        {
            yield return Cleanup(snapshot, gain);
            if (FindRoomyVolume(snapshot) is { } target)
            {
                yield return Move(snapshot, target);
            }
        }

        // Un processeur faible n'a pas d'action propre : l'annoncer dans « À faire » serait trompeur.
        bool Is(string cause) => FindingIds.Is(finding.Id, cause);

        PriorityAction Simple(string title, string? gainText) => new()
        {
            Id = finding.Id,
            Title = title,
            Sentence = finding.Title + ".",
            GainText = gainText,
            Screen = finding.Screen == SuggestedScreen.None ? SuggestedScreen.Diagnostic : finding.Screen,
        };
    }

    private static PriorityAction Cleanup(DiagnosticSnapshot snapshot, long? gain)
    {
        var drive = SystemDrive(snapshot);
        var free = Facts.Space(snapshot.SystemVolume) is { } space
            ? $"Le disque {drive} n'a plus que {Format.Size(space.Free)} libres. "
            : string.Empty;
        return new PriorityAction
        {
            Id = CleanupId,
            Title = $"Libérer de la place sur {drive}",
            Sentence = free + (gain is null
                ? "L'analyse vous dira ce qui peut être nettoyé, sans rien supprimer."
                : "Des fichiers inutiles peuvent être nettoyés ; vous choisissez lesquels avant toute suppression."),
            EstimatedGainBytes = gain,
            GainText = gain is null ? GainToMeasure : $"Gain estimé : environ {Format.Size(gain)}",
            Screen = SuggestedScreen.Cleanup,
        };
    }

    private static PriorityAction Move(DiagnosticSnapshot snapshot, VolumeInfo target) => new()
    {
        Id = MoveId,
        Title = $"Déplacer des dossiers vers {Facts.Drive(target)}",
        Sentence = $"Le disque {Facts.Drive(target)} a {Format.Size(target.FreeBytes)} libres : vos documents, photos ou vidéos peuvent y aller.",
        GainText = GainToMeasure,
        Screen = SuggestedScreen.Move,
    };

    /// <summary>Un autre disque interne, distinct de celui de Windows, en état connu et correct, avec beaucoup de place.</summary>
    private static VolumeInfo? FindRoomyVolume(DiagnosticSnapshot snapshot)
    {
        if (snapshot.SystemVolume is not { DiskNumbers.Count: > 0 } system)
        {
            return null;
        }

        return snapshot.Volumes
            .Where(v => !v.IsSystem
                && v.Kind == VolumeKind.Fixed
                && v.FileSystem?.ToUpperInvariant() is "NTFS" or "REFS"
                && Facts.Space(v)?.Free >= WorthwhileMoveFreeBytes
                && v.DiskNumbers.Count > 0
                && !v.DiskNumbers.Intersect(system.DiskNumbers).Any()
                && Facts.DisksOf(snapshot, v).Any()
                && Facts.DisksOf(snapshot, v).All(d => !Facts.IsFailing(d) && d.Health.State != HealthState.Warning))
            .MaxBy(v => v.FreeBytes);
    }

    private static string SystemDrive(DiagnosticSnapshot snapshot) =>
        snapshot.SystemVolume is { } volume ? Facts.Drive(volume) : "C:";
}
