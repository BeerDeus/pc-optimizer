using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

/// <summary>
/// Une règle regarde une seule cause. Invariant : si une donnée nécessaire est inconnue, elle ne dit rien.
/// </summary>
internal interface IVerdictRule
{
    IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot);
}

/// <summary>Lectures communes aux règles, avec rejet des valeurs incohérentes.</summary>
internal static class Facts
{
    /// <summary>Le disque annonce sa panne, ou Windows le déclare hors service.</summary>
    public static bool IsFailing(PhysicalDisk disk) =>
        disk.Health.State == HealthState.Unhealthy || disk.Health.PredictsFailure == true;

    /// <summary>Vrai si un disque portant C: est en panne annoncée : nettoyage et déplacement sont alors bloqués.</summary>
    public static bool IsSystemStorageFailing(DiagnosticSnapshot snapshot) =>
        snapshot.SystemVolume is { } volume && DisksOf(snapshot, volume).Any(IsFailing);

    public static IEnumerable<PhysicalDisk> DisksOf(DiagnosticSnapshot snapshot, VolumeInfo volume) =>
        snapshot.Disks.Where(d => volume.DiskNumbers.Contains(d.Number));

    /// <summary>Espace libre et taille, ou <c>null</c> si l'une des deux valeurs manque ou est absurde.</summary>
    public static (long Free, long Total, double FreeRatio)? Space(VolumeInfo? volume) =>
        volume is { TotalBytes: > 0 and var total, FreeBytes: >= 0 and var free } && free <= total
            ? (free, total, (double)free / total)
            : null;

    public static (long Available, long Total, double Used)? Memory(MemoryInfo memory) =>
        memory is { TotalBytes: > 0 and var total, AvailableBytes: >= 0 and var available } && available <= total
            ? (available, total, 1d - ((double)available / total))
            : null;

    public static int? Temperature(int? celsius) =>
        celsius is >= VerdictThresholds.PlausibleTemperatureMin and <= VerdictThresholds.PlausibleTemperatureMax
            ? celsius
            : null;

    /// <summary>« C:\ » devient « C: ».</summary>
    public static string Drive(VolumeInfo volume) => volume.Root.TrimEnd('\\', '/');

    /// <summary>« Le disque C: », « Le disque D: et E: » ou « Le disque Samsung 980 ».</summary>
    public static string Describe(PhysicalDisk disk)
    {
        if (disk.DriveLetters.Count > 0)
        {
            return "disque " + Join(disk.DriveLetters);
        }

        return string.IsNullOrWhiteSpace(disk.Model) ? $"disque n° {disk.Number}" : "disque " + disk.Model.Trim();
    }

    public static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " et " + items[^1],
    };

    /// <summary>Les programmes que l'utilisateur peut fermer, du plus gros au plus petit en mémoire.</summary>
    public static IReadOnlyList<ProcessUsage> LargestPrograms(DiagnosticSnapshot snapshot, int count) =>
        [.. snapshot.Processes
            .Where(p => p.MemoryBytes > 0 && KnownProcesses.IsClosable(p))
            .OrderByDescending(p => p.MemoryBytes)
            .Take(count)];

    public static string NameWithMemory(ProcessUsage process) =>
        $"{KnownProcesses.DisplayName(process)} ({Format.Size(process.MemoryBytes)})";
}
