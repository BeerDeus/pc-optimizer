using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>Compteurs cumulés du processeur, en unités de 100 ns.</summary>
/// <param name="Kernel">Temps noyau ; Windows y inclut le temps d'inactivité.</param>
public readonly record struct CpuTimes(long Idle, long Kernel, long User);

/// <summary>Transforme deux relevés de compteurs en activité mesurée.</summary>
public static class ActivityCalculator
{
    public const int MaximumGroups = 40;

    public static double? CpuLoad(CpuTimes start, CpuTimes end)
    {
        var total = end.Kernel - start.Kernel + (end.User - start.User);
        var idle = end.Idle - start.Idle;
        return total <= 0 || idle < 0 ? null : Math.Clamp(1d - ((double)idle / total), 0, 1);
    }

    /// <summary>
    /// Regroupe les processus par programme et garde les plus gros, tour à tour par processeur, mémoire et disque :
    /// un programme énorme sur un seul des trois critères n'est jamais oublié.
    /// </summary>
    /// <param name="start">Premier relevé.</param>
    /// <param name="end">Second relevé : seuls les processus encore présents sont gardés.</param>
    /// <param name="elapsed">Durée entre les relevés.</param>
    /// <param name="logicalCores">Nombre de processeurs logiques de la machine.</param>
    /// <param name="maximum">Nombre maximal de programmes renvoyés.</param>
    public static IReadOnlyList<ProcessUsage> Processes(
        IReadOnlyList<ProcessSample> start,
        IReadOnlyList<ProcessSample> end,
        TimeSpan elapsed,
        int logicalCores,
        int maximum = MaximumGroups)
    {
        var before = start.DistinctBy(p => (p.Id, p.StartTicks)).ToDictionary(p => (p.Id, p.StartTicks));
        var measurable = elapsed > TimeSpan.Zero && logicalCores > 0;
        var groups = end
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                long cpu = 0, memory = 0, io = 0;
                foreach (var process in group)
                {
                    // Absent du premier relevé : lancé entre-temps, tous ses compteurs datent donc de la mesure.
                    var previous = before.GetValueOrDefault((process.Id, process.StartTicks));
                    cpu += Math.Max(0, process.CpuTicks - (previous?.CpuTicks ?? 0));
                    io += Math.Max(0, process.IoBytes - (previous?.IoBytes ?? 0));
                    memory += process.MemoryBytes;
                }

                return new ProcessUsage
                {
                    Name = group.First().Name,
                    InstanceCount = group.Count(),
                    MemoryBytes = memory,
                    CpuLoad = measurable ? Math.Clamp((double)cpu / elapsed.Ticks / logicalCores, 0, 1) : null,
                    DiskBytesPerSecond = measurable ? (long)(io / elapsed.TotalSeconds) : null,
                };
            })
            .ToList();

        var rankings = new[]
        {
            groups.OrderByDescending(g => g.CpuLoad).ThenByDescending(g => g.MemoryBytes).ToList(),
            groups.OrderByDescending(g => g.MemoryBytes).ToList(),
            groups.OrderByDescending(g => g.DiskBytesPerSecond).ThenByDescending(g => g.MemoryBytes).ToList(),
        };
        var kept = new HashSet<ProcessUsage>(ReferenceEqualityComparer.Instance);
        for (var rank = 0; rank < groups.Count && kept.Count < maximum; rank++)
        {
            foreach (var ranking in rankings)
            {
                if (kept.Count < maximum)
                {
                    kept.Add(ranking[rank]);
                }
            }
        }

        return [.. kept.OrderByDescending(g => g.CpuLoad).ThenByDescending(g => g.MemoryBytes)];
    }
}
