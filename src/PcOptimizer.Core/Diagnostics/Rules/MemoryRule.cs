using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

/// <summary>
/// Produit au plus UNE cause « mémoire ». Manque de RAM, programme trop gourmand et trop de programmes ouverts
/// donnent les mêmes symptômes : les annoncer ensemble serait se répéter.
/// </summary>
internal sealed class MemoryRule : IVerdictRule
{
    private const int NamedPrograms = 3;

    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        var finding = NotEnoughMemory(snapshot) ?? GreedyProgram(snapshot) ?? TooManyPrograms(snapshot);
        return finding is null ? [] : [finding];
    }

    private static Finding? NotEnoughMemory(DiagnosticSnapshot snapshot)
    {
        if (snapshot.Memory.TotalBytes is not (> 0 and var total) || total >= VerdictThresholds.LowMemoryBytes)
        {
            return null;
        }

        var usage = Facts.Memory(snapshot.Memory);
        Impact impact;
        if (total < VerdictThresholds.VeryLowMemoryBytes)
        {
            impact = Impact.High;
        }
        else if (usage is not { Used: >= VerdictThresholds.LowMemoryUsedMedium and var used }
            || (IsSaturated(snapshot.Memory) && FindGreedy(snapshot) is not null))
        {
            return null;
        }
        else
        {
            impact = used >= VerdictThresholds.LowMemoryUsedHigh ? Impact.High : Impact.Medium;
        }

        var programs = Facts.LargestPrograms(snapshot, NamedPrograms);
        var freeSlot = snapshot.Memory is { ModuleCount: > 0 and var modules, SlotCount: { } slots } && slots > modules;
        return new Finding
        {
            Id = FindingIds.MemoryLow,
            Impact = impact,
            Kind = FindingKind.Hardware,
            Title = "Ce PC manque de mémoire vive (RAM)",
            Explanation = $"Windows dispose de {Format.Size(total)} de mémoire vive. "
                + "C'est peu pour Windows et les programmes actuels : quand elle est pleine, le PC utilise le disque à la place, ce qui est beaucoup plus lent.",
            Recommendation = "La vraie solution est d'ajouter de la mémoire, si votre PC le permet"
                + (freeSlot ? " (un emplacement semble libre)" : string.Empty)
                + ". En attendant, ouvrez moins de programmes et d'onglets à la fois.",
            Evidence = Evidence(snapshot.Memory, programs),
        };
    }

    private static Finding? GreedyProgram(DiagnosticSnapshot snapshot)
    {
        if (!IsSaturated(snapshot.Memory) || FindGreedy(snapshot) is not { } program)
        {
            return null;
        }

        var name = KnownProcesses.DisplayName(program);
        var share = (double)(program.MemoryBytes ?? 0) / (snapshot.Memory.TotalBytes ?? 1);
        return new Finding
        {
            Id = FindingIds.MemoryProgram,
            Impact = Impact.High,
            Kind = FindingKind.Software,
            Title = $"{name} occupe une grande partie de la mémoire",
            Explanation = $"La mémoire vive est presque pleine, et ce programme en utilise à lui seul {Format.Size(program.MemoryBytes)}, "
                + $"soit {Format.Percent(share)} du total. C'est lui qui ralentit le PC en ce moment, pas un manque de mémoire.",
            Recommendation = $"Enregistrez votre travail, puis fermez {name} et rouvrez-le. S'il recommence, vérifiez s'il existe une mise à jour de ce programme.",
            Evidence = Evidence(snapshot.Memory, Facts.LargestPrograms(snapshot, NamedPrograms)),
        };
    }

    private static Finding? TooManyPrograms(DiagnosticSnapshot snapshot)
    {
        if (!IsSaturated(snapshot.Memory))
        {
            return null;
        }

        var programs = Facts.LargestPrograms(snapshot, NamedPrograms);
        var names = programs.Count == 0
            ? string.Empty
            : $" Les plus gros : {Facts.Join([.. programs.Select(Facts.NameWithMemory)])}.";
        return new Finding
        {
            Id = FindingIds.MemorySaturated,
            Impact = Impact.High,
            Kind = FindingKind.Software,
            Title = "La mémoire est presque pleine en ce moment",
            Explanation = "Les programmes ouverts utilisent ensemble presque toute la mémoire vive, "
                + "et le PC se sert alors du disque à la place, ce qui est plus lent." + names,
            Recommendation = "Fermez les programmes et les onglets dont vous ne vous servez pas. "
                + "Si cela arrive tous les jours, ajouter de la mémoire est une bonne idée.",
            Evidence = Evidence(snapshot.Memory, programs),
        };
    }

    private static bool IsSaturated(MemoryInfo memory)
    {
        var physical = Facts.Memory(memory) is
        {
            Used: >= VerdictThresholds.SaturatedMemoryUsed,
            Available: < VerdictThresholds.SaturatedMemoryAvailableBytes,
        };
        var commit = memory is { CommitUsedBytes: > 0 and var used, CommitLimitBytes: > 0 and var limit }
            && (double)used / limit >= VerdictThresholds.SaturatedCommit;
        return memory.TotalBytes > 0 && (physical || commit);
    }

    private static ProcessUsage? FindGreedy(DiagnosticSnapshot snapshot)
    {
        var total = snapshot.Memory.TotalBytes ?? 0;
        var share = total < VerdictThresholds.LowMemoryBytes
            ? VerdictThresholds.GreedyProgramShareLowMemory
            : VerdictThresholds.GreedyProgramShare;
        return total > 0
            ? Facts.LargestPrograms(snapshot, 1).FirstOrDefault(p => p.MemoryBytes >= total * share)
            : null;
    }

    private static List<string> Evidence(MemoryInfo memory, IReadOnlyList<ProcessUsage> programs)
    {
        var lines = new List<string> { $"Mémoire utilisable par Windows : {Format.Size(memory.TotalBytes)}" };
        if (Facts.Memory(memory) is { } usage)
        {
            lines.Add($"Occupée : {Format.Percent(usage.Used)}, disponible : {Format.Size(usage.Available)}");
        }

        if (memory is { CommitUsedBytes: { } used, CommitLimitBytes: { } limit })
        {
            lines.Add($"Mémoire réservée : {Format.Size(used)} sur {Format.Size(limit)}");
        }

        lines.AddRange(programs.Select(Facts.NameWithMemory));
        return lines;
    }
}
