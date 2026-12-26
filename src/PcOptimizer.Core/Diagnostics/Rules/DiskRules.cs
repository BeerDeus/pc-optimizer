using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

/// <summary>Panne annoncée, sur n'importe quel disque : c'est la seule cause « critique », car des fichiers sont en jeu.</summary>
internal sealed class DiskFailureRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        foreach (var disk in snapshot.Disks.Where(Facts.IsFailing))
        {
            var announced = disk.Health.PredictsFailure == true;
            yield return new Finding
            {
                Id = $"{FindingIds.DiskFailure}.{disk.Number}",
                Impact = Impact.Critical,
                Kind = FindingKind.Hardware,
                Title = announced
                    ? $"Le {Facts.Describe(disk)} annonce une panne"
                    : $"Le {Facts.Describe(disk)} est en mauvais état",
                Explanation = (announced
                        ? "Ce disque signale lui-même qu'il risque de tomber en panne. "
                        : "Windows signale que ce disque ne fonctionne plus correctement. ")
                    + "Il peut s'arrêter sans prévenir et vos fichiers seraient alors perdus. Aucun logiciel ne peut le réparer.",
                Recommendation = "Sauvegardez vos fichiers maintenant sur un autre disque ou une clé USB, puis faites remplacer ce disque. "
                    + "En attendant, le nettoyage et le déplacement sont bloqués sur ce disque.",
                Evidence = DiskEvidence.For(disk),
            };
        }
    }
}

/// <summary>Usure ou premiers signes de faiblesse, sans panne annoncée.</summary>
internal sealed class DiskWearRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        foreach (var disk in snapshot.Disks.Where(d => !Facts.IsFailing(d)))
        {
            var worn = disk.Health.WearPercent >= VerdictThresholds.DiskWearPercent;
            var errors = disk.Health.PendingSectors > 0 || disk.Health.UncorrectableErrors > 0;
            if (disk.Health.State != HealthState.Warning && !worn && !errors)
            {
                continue;
            }

            yield return new Finding
            {
                Id = $"{FindingIds.DiskWear}.{disk.Number}",
                Impact = Impact.Medium,
                Kind = FindingKind.Hardware,
                Title = worn && !errors
                    ? $"Le {Facts.Describe(disk)} approche de la fin de sa durée de vie prévue"
                    : $"Le {Facts.Describe(disk)} montre des signes de faiblesse",
                Explanation = worn && !errors
                    ? "Un SSD s'use à force d'écritures. Celui-ci fonctionne encore, mais il a presque atteint la durée de vie prévue par son fabricant."
                    : "Ce disque fonctionne encore, mais certaines de ses mesures ne sont pas normales. Cela ne veut pas dire qu'il va tomber en panne demain.",
                Recommendation = "Gardez une copie récente de vos fichiers importants ailleurs que sur ce disque et prévoyez son remplacement.",
                Evidence = DiskEvidence.For(disk),
            };
        }
    }
}

/// <summary>Windows sur un disque dur classique : la cause de lenteur la plus nette, et la plus franche à dire.</summary>
internal sealed class SystemOnHddRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        if (snapshot.SystemVolume is not { DiskNumbers.Count: > 0 } volume)
        {
            yield break;
        }

        // Un disque virtuel annonce un type qui ne dit rien du matériel réel.
        var disks = Facts.DisksOf(snapshot, volume).ToList();
        if (disks.Count != volume.DiskNumbers.Distinct().Count()
            || disks.Any(d => d.Media != MediaKind.Hdd || d.Bus == BusKind.Virtual))
        {
            yield break;
        }

        yield return new Finding
        {
            Id = FindingIds.SystemOnHdd,
            Impact = Impact.High,
            Kind = FindingKind.Hardware,
            Title = "Windows est installé sur un disque dur classique (lent)",
            Explanation = "Windows et vos programmes lisent sans arrêt des milliers de petits fichiers, et un disque dur classique le fait très lentement. "
                + "Aucun nettoyage, avec cet outil ou un autre, ne le rendra rapide.",
            Recommendation = "La vraie solution est de remplacer ce disque par un SSD (rapide). C'est souvent l'amélioration la plus visible "
                + "que l'on puisse apporter à un PC. Un réparateur peut y copier Windows et vos fichiers.",
            Evidence = [.. disks.Select(d => $"{Format.Text(d.Model)} : disque dur classique, {Format.Size(d.SizeBytes)}")],
        };
    }
}

/// <summary>Disque trop chaud, avec des seuils propres à chaque technologie.</summary>
internal sealed class DiskTemperatureRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        // Un disque déjà signalé en panne doit être remplacé : sa température figure dans ses mesures, sans seconde alerte.
        foreach (var disk in snapshot.Disks.Where(d => !Facts.IsFailing(d)))
        {
            if (Facts.Temperature(disk.Health.TemperatureCelsius) is not { } temperature || Limits(disk) is not { } limits
                || temperature < limits.Hot)
            {
                continue;
            }

            yield return new Finding
            {
                Id = $"{FindingIds.DiskHot}.{disk.Number}",
                Impact = temperature >= limits.VeryHot ? Impact.High : Impact.Medium,
                Kind = FindingKind.Hardware,
                Title = $"Le {Facts.Describe(disk)} est trop chaud ({Format.Temperature(temperature)})",
                Explanation = "Un disque trop chaud ralentit pour se protéger, et sa durée de vie diminue si cela dure.",
                Recommendation = "Dégagez les aérations du PC, dépoussiérez-les et posez le PC sur une surface dure. Si la température reste haute, faites vérifier la ventilation.",
                Evidence =
                [
                    $"Température mesurée : {Format.Temperature(temperature)}",
                    $"Seuil d'alerte pour ce type de disque : {Format.Temperature(limits.Hot)}",
                ],
            };
        }
    }

    private static (int Hot, int VeryHot)? Limits(PhysicalDisk disk) => (disk.Bus, disk.Media) switch
    {
        (_, MediaKind.Hdd) => (VerdictThresholds.HddHot, VerdictThresholds.HddVeryHot),
        (BusKind.Nvme, _) => (VerdictThresholds.NvmeHot, VerdictThresholds.NvmeVeryHot),
        (BusKind.Sata, MediaKind.Ssd) => (VerdictThresholds.SataHot, VerdictThresholds.SataVeryHot),

        // Technologie incertaine (USB, RAID…) : on retient les limites les plus tolérantes pour ne pas alerter à tort.
        (_, MediaKind.Ssd) => (VerdictThresholds.NvmeHot, VerdictThresholds.NvmeVeryHot),
        _ => null,
    };
}

internal static class DiskEvidence
{
    /// <summary>Uniquement les mesures connues : une liste de « inconnu » n'aide personne.</summary>
    public static IReadOnlyList<string> For(PhysicalDisk disk)
    {
        var health = disk.Health;
        var lines = new List<string>();
        Add(!string.IsNullOrWhiteSpace(disk.Model), $"Modèle : {disk.Model?.Trim()}");
        Add(health.State != HealthState.Unknown, $"État annoncé par Windows : {ReportLabels.Health(health.State)}");
        Add(health.PredictsFailure == true, "Le disque prévoit sa propre panne (SMART)");
        Add(health.WearPercent is not null, $"Usure : {health.WearPercent}\u00A0% de la durée de vie prévue");
        Add(health.SparePercent is not null, $"Réserve restante : {health.SparePercent}\u00A0%");
        Add(health.ReallocatedSectors > 0, $"Secteurs remplacés : {Format.Count(health.ReallocatedSectors ?? 0)}");
        Add(health.PendingSectors > 0, $"Secteurs en attente : {Format.Count(health.PendingSectors ?? 0)}");
        Add(health.UncorrectableErrors > 0, $"Erreurs non corrigées : {Format.Count(health.UncorrectableErrors ?? 0)}");
        Add(health.PowerOnHours is not null, $"Heures de fonctionnement : {Format.Count(health.PowerOnHours ?? 0)}");
        Add(Facts.Temperature(health.TemperatureCelsius) is not null, $"Température : {Format.Temperature(health.TemperatureCelsius)}");
        return lines;

        void Add(bool known, string line)
        {
            if (known)
            {
                lines.Add(line);
            }
        }
    }
}
