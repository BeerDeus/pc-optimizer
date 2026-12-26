using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

internal sealed class SystemVolumeFullRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        if (snapshot.SystemVolume is not { } volume || Facts.Space(volume) is not { } space || ImpactOf(space) is not { } impact)
        {
            yield break;
        }

        var drive = Facts.Drive(volume);
        yield return new Finding
        {
            Id = FindingIds.SystemVolumeFull,
            Impact = impact,
            Kind = FindingKind.Storage,
            Title = impact == Impact.High ? $"Le disque {drive} est presque plein" : $"Le disque {drive} se remplit",
            Explanation = $"Il reste {Format.Size(space.Free)} libres sur {Format.Size(space.Total)}. "
                + "Windows a besoin de place pour travailler et pour installer ses mises à jour ; quand elle manque, tout ralentit.",
            Recommendation = Facts.IsSystemStorageFailing(snapshot)
                ? "Occupez-vous d'abord de la sauvegarde : le nettoyage est bloqué tant que ce disque est en mauvais état."
                : "Commencez par le nettoyage, puis regardez quels dossiers prennent le plus de place.",
            Evidence =
            [
                $"Libre : {Format.Size(space.Free)} ({Format.Percent(space.FreeRatio)})",
                $"Taille : {Format.Size(space.Total)}",
            ],
            Screen = Facts.IsSystemStorageFailing(snapshot) ? SuggestedScreen.None : SuggestedScreen.Cleanup,
        };
    }

    private static Impact? ImpactOf((long Free, long Total, double FreeRatio) space)
    {
        if (space.Free < VerdictThresholds.SystemFreeAlwaysHighBytes
            || (space.FreeRatio < VerdictThresholds.SystemFreeHigh && space.Free < VerdictThresholds.SystemFreeHighBytes))
        {
            return Impact.High;
        }

        return space.Free < VerdictThresholds.SystemFreeAlwaysMediumBytes
            || (space.FreeRatio < VerdictThresholds.SystemFreeMedium && space.Free < VerdictThresholds.SystemFreeMediumBytes)
            ? Impact.Medium
            : null;
    }
}

/// <summary>Un disque de données plein ne ralentit pas Windows : simple remarque.</summary>
internal sealed class OtherVolumeFullRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        foreach (var volume in snapshot.Volumes.Where(v => !v.IsSystem && v.Kind == VolumeKind.Fixed))
        {
            if (Facts.Space(volume) is not { } space
                || space.Total < VerdictThresholds.OtherVolumeMinimumBytes
                || space.FreeRatio >= VerdictThresholds.OtherVolumeFree
                || space.Free >= VerdictThresholds.OtherVolumeFreeBytes)
            {
                continue;
            }

            var drive = Facts.Drive(volume);
            yield return new Finding
            {
                Id = $"{FindingIds.OtherVolumeFull}.{drive.TrimEnd(':')}",
                Impact = Impact.Low,
                Kind = FindingKind.Storage,
                Title = $"Le disque {drive} est presque plein",
                Explanation = $"Il reste {Format.Size(space.Free)} libres sur {Format.Size(space.Total)}. "
                    + "Cela ne ralentit pas Windows, mais vous ne pourrez bientôt plus y enregistrer de fichiers.",
                Recommendation = "Supprimez ou déplacez vous-même ce dont vous n'avez plus besoin sur ce disque.",
                Evidence = [$"Libre : {Format.Size(space.Free)} ({Format.Percent(space.FreeRatio)})"],
            };
        }
    }
}
