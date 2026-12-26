namespace PcOptimizer.Core.Diagnostics;

/// <summary>Identifiants stables des causes. Pour un disque précis, le numéro ou la lettre est ajouté : « disk.failure.0 ».</summary>
public static class FindingIds
{
    public const string DiskFailure = "disk.failure";
    public const string DiskWear = "disk.wear";
    public const string DiskHot = "disk.hot";
    public const string SystemOnHdd = "disk.system.hdd";
    public const string MemoryLow = "memory.low";
    public const string MemoryProgram = "memory.program";
    public const string MemorySaturated = "memory.saturated";
    public const string SystemVolumeFull = "volume.system.full";
    public const string OtherVolumeFull = "volume.other.full";
    public const string CpuWeak = "cpu.weak";
    public const string CpuBusy = "cpu.busy";
    public const string CpuHot = "cpu.hot";
    public const string StartupMany = "startup.many";
    public const string RebootPending = "system.reboot";
    public const string LongUptime = "system.uptime";
    public const string Windows10Support = "system.windows10";
    public const string PowerSaver = "system.power";

    /// <summary>Vrai si <paramref name="id"/> est cette cause, avec ou sans suffixe de disque.</summary>
    public static bool Is(string id, string cause)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(cause);
        return id == cause || (id.StartsWith(cause, StringComparison.Ordinal) && id[cause.Length] == '.');
    }
}
