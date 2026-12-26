using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>Windows, processeur, mémoire et carte graphique : lectures ponctuelles, sans WMI sauf mention contraire.</summary>
internal static class SystemReader
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string CurrentControlSet = @"SYSTEM\CurrentControlSet\";

    /// <summary><see cref="OsInfo.IsLaptop"/> ne tient compte ici que de la batterie.</summary>
    public static OsInfo ReadOs()
    {
        // Depuis .NET 5, cette propriété donne la vraie version (RtlGetVersion), quel que soit le manifeste.
        var build = Environment.OSVersion.Version.Build;
        return new OsInfo
        {
            Name = SystemFacts.WindowsName(
                ReadString(CurrentVersion, "ProductName"),
                ReadString(CurrentVersion, "EditionID"),
                ReadString(CurrentVersion, "InstallationType"),
                build),
            DisplayVersion = ReadString(CurrentVersion, "DisplayVersion") ?? ReadString(CurrentVersion, "ReleaseId"),
            Build = build,
            Revision = ReadNumber(CurrentVersion, "UBR"),
            Is64Bit = Environment.Is64BitOperatingSystem,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            FastStartupEnabled = SystemFacts.FastStartup(
                ReadNumber(CurrentControlSet + @"Control\Session Manager\Power", "HiberbootEnabled"),
                ReadNumber(@"SOFTWARE\Policies\Microsoft\Windows\System", "HiberbootEnabled"),
                ReadNumber(CurrentControlSet + @"Control\Power", "HibernateEnabled")),
            RebootPending = ReadRebootPending(),
            IsLaptop = ReadHasBattery(),
            PowerPlan = DiagnosticsNative.ActivePowerPlanName(),
        };
    }

    /// <summary>Châssis déclarés par le fabricant (WMI).</summary>
    public static IReadOnlyList<int> ReadChassisTypes(CancellationToken cancellationToken) =>
        HardwareRows.ChassisTypes(
            WmiReader.Query(WmiReader.Cimv2, "SELECT ChassisTypes FROM Win32_SystemEnclosure", cancellationToken));

    public static CpuInfo ReadCpu()
    {
        const string Processor = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
        var logical = LogicalProcessorCount();
        return new CpuInfo
        {
            Name = ReadString(Processor, "ProcessorNameString") is { } name
                ? string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                : null,
            LogicalCores = logical,
            PhysicalCores = ReadPhysicalCores(),
            MaxMegahertz = ReadMaxMegahertz(logical) ?? (int?)Plausible.Positive(ReadNumber(Processor, "~MHz")),
        };
    }

    public static int LogicalProcessorCount()
    {
        // Environment.ProcessorCount se limite aux processeurs autorisés pour ce programme.
        var count = DiagnosticsNative.GetActiveProcessorCount(DiagnosticsNative.AllProcessorGroups);
        return count > 0 ? (int)count : Environment.ProcessorCount;
    }

    public static CpuTimes? ReadCpuTimes() =>
        DiagnosticsNative.GetSystemTimes(out var idle, out var kernel, out var user) ? new CpuTimes(idle, kernel, user) : null;

    /// <exception cref="Win32Exception">Compteurs illisibles.</exception>
    public static unsafe MemoryInfo ReadMemory()
    {
        var status = new DiagnosticsNative.MemoryStatusEx { Length = (uint)sizeof(DiagnosticsNative.MemoryStatusEx) };
        if (!DiagnosticsNative.GlobalMemoryStatusEx(ref status))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var hasCommit = DiagnosticsNative.GetPerformanceInfo(
            out var performance, (uint)sizeof(DiagnosticsNative.PerformanceInformation));
        return new MemoryInfo
        {
            TotalBytes = (long)status.TotalPhysical,
            AvailableBytes = (long)status.AvailablePhysical,
            CommitUsedBytes = hasCommit ? (long)(performance.CommitTotal * performance.PageSize) : null,
            CommitLimitBytes = hasCommit ? (long)(performance.CommitLimit * performance.PageSize) : null,
        };
    }

    /// <summary>Barrettes de mémoire (WMI).</summary>
    public static MemoryModules ReadMemoryModules(CancellationToken cancellationToken) =>
        MemoryModules.Read(
            WmiReader.Query(
                WmiReader.Cimv2, "SELECT ConfiguredClockSpeed, Speed, SMBIOSMemoryType FROM Win32_PhysicalMemory", cancellationToken),
            WmiReader.Query(WmiReader.Cimv2, "SELECT Use, MemoryDevices FROM Win32_PhysicalMemoryArray", cancellationToken));

    /// <summary>Cartes graphiques (WMI, puis registre pour la mémoire).</summary>
    public static IReadOnlyList<GpuInfo> ReadGpus(CancellationToken cancellationToken) =>
        HardwareRows.Gpus(
            WmiReader.Query(
                WmiReader.Cimv2, "SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController", cancellationToken),
            ReadGpuMemory);

    private static long? ReadGpuMemory(string pnpDeviceId)
    {
        // Le périphérique désigne sa clé de pilote (« {classe}\0001 ») : aucune confusion entre deux cartes du même modèle.
        if (ReadString(CurrentControlSet + @"Enum\" + pnpDeviceId, "Driver") is not { } driver)
        {
            return null;
        }

        return ReadValue(CurrentControlSet + @"Control\Class\" + driver, "HardwareInformation.qwMemorySize") switch
        {
            long value => value,
            byte[] { Length: 8 } bytes => BitConverter.ToInt64(bytes),
            _ => null,
        };
    }

    private static bool? ReadRebootPending()
    {
        // PendingFileRenameOperations est volontairement ignoré : de nombreux programmes y laissent des entrées en permanence.
        string[] markers =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
        ];
        bool? pending = false;
        foreach (var marker in markers)
        {
            try
            {
                using var machine = OpenMachine();
                using var key = machine.OpenSubKey(marker);
                if (key is not null)
                {
                    return true;
                }
            }
            catch (Exception e) when (IsRegistryFailure(e))
            {
                // Un marqueur illisible empêche d'affirmer qu'aucun redémarrage n'est attendu.
                pending = null;
            }
        }

        return pending;
    }

    private static bool? ReadHasBattery() =>
        DiagnosticsNative.GetSystemPowerStatus(out var status) ? SystemFacts.HasBattery(status.BatteryFlag) : null;

    private static unsafe int? ReadPhysicalCores()
    {
        uint size = 0;
        DiagnosticsNative.GetLogicalProcessorInformationEx(DiagnosticsNative.RelationProcessorCore, null, ref size);
        if (size == 0)
        {
            return null;
        }

        var buffer = new byte[size];
        fixed (byte* pointer = buffer)
        {
            return DiagnosticsNative.GetLogicalProcessorInformationEx(DiagnosticsNative.RelationProcessorCore, pointer, ref size)
                ? ProcessorTopology.CountCores(buffer.AsSpan(0, (int)size))
                : null;
        }
    }

    private static unsafe int? ReadMaxMegahertz(int logicalCount)
    {
        var processors = new DiagnosticsNative.ProcessorPowerInformation[logicalCount];
        fixed (DiagnosticsNative.ProcessorPowerInformation* pointer = processors)
        {
            var size = (uint)(logicalCount * sizeof(DiagnosticsNative.ProcessorPowerInformation));
            if (DiagnosticsNative.CallNtPowerInformation(DiagnosticsNative.ProcessorInformation, null, 0, pointer, size) != 0)
            {
                return null;
            }
        }

        // Les processeurs hybrides ont des cœurs de vitesses différentes : la plus haute est celle annoncée par le fabricant.
        return (int?)Plausible.Positive(processors.Max(p => p.MaxMhz));
    }

    private static RegistryKey OpenMachine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static object? ReadValue(string path, string name)
    {
        try
        {
            using var machine = OpenMachine();
            using var key = machine.OpenSubKey(path);
            return key?.GetValue(name);
        }
        catch (Exception e) when (IsRegistryFailure(e))
        {
            // Valeur protégée ou clé supprimée entre-temps : inconnue.
            return null;
        }
    }

    private static string? ReadString(string path, string name) =>
        ReadValue(path, name) is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static int? ReadNumber(string path, string name) => ReadValue(path, name) as int?;

    private static bool IsRegistryFailure(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException;
}
