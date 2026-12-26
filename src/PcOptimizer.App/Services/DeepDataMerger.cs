using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Services;

/// <summary>Ajoute les mesures lues avec l'accord administrateur, sans jamais effacer ni adoucir ce qui était déjà connu.</summary>
public static class DeepDataMerger
{
    public static DiagnosticSnapshot Merge(DiagnosticSnapshot snapshot, DeepDiagnostics deep)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(deep);
        var temperature = deep.CpuTemperatureCelsius ?? snapshot.Cpu.TemperatureCelsius;
        return snapshot with
        {
            IncludesDeepData = true,
            Cpu = snapshot.Cpu with { TemperatureCelsius = temperature },
            Disks =
            [
                .. snapshot.Disks.Select(disk => deep.DiskHealthByNumber.TryGetValue(disk.Number, out var health)
                    ? disk with { Health = Merge(disk.Health, health) }
                    : disk),
            ],
            Unavailable = temperature is null
                ? snapshot.Unavailable
                : [.. snapshot.Unavailable.Where(u => !u.Contains("température du processeur", StringComparison.OrdinalIgnoreCase))],
        };
    }

    private static DiskHealth Merge(DiskHealth current, DiskHealth deep) => new()
    {
        State = (HealthState)Math.Max((int)current.State, (int)deep.State),
        PredictsFailure = current.PredictsFailure is true || deep.PredictsFailure is true
            ? true
            : deep.PredictsFailure ?? current.PredictsFailure,
        TemperatureCelsius = deep.TemperatureCelsius ?? current.TemperatureCelsius,
        WearPercent = deep.WearPercent ?? current.WearPercent,
        SparePercent = deep.SparePercent ?? current.SparePercent,
        PowerOnHours = deep.PowerOnHours ?? current.PowerOnHours,
        ReallocatedSectors = deep.ReallocatedSectors ?? current.ReallocatedSectors,
        PendingSectors = deep.PendingSectors ?? current.PendingSectors,
        UncorrectableErrors = deep.UncorrectableErrors ?? current.UncorrectableErrors,
    };
}
