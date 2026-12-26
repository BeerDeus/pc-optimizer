using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcOptimizer.Windows.Interop;

/// <summary>Lectures système du diagnostic. Aucune de ces fonctions ne modifie quoi que ce soit.</summary>
internal static partial class DiagnosticsNative
{
    public const uint IoctlStorageQueryProperty = 0x002D_1400;
    public const uint IoctlStoragePredictFailure = 0x002D_1100;
    public const uint IoctlStorageCheckVerify2 = 0x002D_0800;
    public const uint IoctlDiskGetDriveGeometryEx = 0x0007_00A0;
    public const uint IoctlVolumeGetDiskExtents = 0x0056_0000;

    public const uint StorageDeviceProperty = 0;
    public const uint StorageDeviceSeekPenaltyProperty = 7;
    public const uint StorageDeviceTrimProperty = 8;
    public const uint StorageAdapterProtocolSpecificProperty = 49;
    public const uint StorageDeviceProtocolSpecificProperty = 50;
    public const uint StorageDeviceTemperatureProperty = 52;

    public const int ErrorNotReady = 21;
    public const int ErrorInsufficientBuffer = 122;
    public const int ErrorMoreData = 234;
    public const int ErrorMediaChanged = 1110;
    public const int ErrorNoMediaInDrive = 1112;

    public const int SystemProcessInformation = 5;
    public const int StatusInfoLengthMismatch = unchecked((int)0xC000_0004);

    public const int RelationProcessorCore = 0;
    public const ushort AllProcessorGroups = 0xFFFF;
    public const int ProcessorInformation = 11;

    public const uint ProcessQueryLimitedInformation = 0x1000;

    private const uint FailCriticalErrors = 0x0001;
    private const uint NoOpenFileErrorBox = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool DeviceIoControl(
        SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true)]
    public static unsafe partial uint QueryDosDevice(char* name, char* target, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetVolumeInformation(
        string root, char* label, uint labelLength, out uint serial, out uint maximumComponent, out uint flags, char* fileSystem, uint fileSystemLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetPerformanceInfo(out PerformanceInformation information, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("ntdll.dll")]
    public static unsafe partial int NtQuerySystemInformation(int infoClass, void* buffer, uint size, out uint returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetLogicalProcessorInformationEx(int relation, byte* buffer, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint GetActiveProcessorCount(ushort group);

    [LibraryImport("powrprof.dll")]
    public static unsafe partial int CallNtPowerInformation(int level, void* input, uint inputSize, void* output, uint outputSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial uint PowerGetActiveScheme(nint root, Guid** scheme);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial uint PowerReadFriendlyName(
        nint root, Guid* scheme, Guid* subgroup, Guid* setting, byte* buffer, ref uint size);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial nint LocalFree(void* memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* name, ref uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadErrorMode(uint mode, out uint previous);

    /// <summary>Empêche Windows d'afficher « Insérez un disque » pour ce thread.</summary>
    public static void SilenceDriveErrors() => SetThreadErrorMode(FailCriticalErrors | NoOpenFileErrorBox, out _);

    /// <summary>Envoie une requête de lecture et renvoie la réponse, ou <c>null</c> si le périphérique la refuse.</summary>
    public static unsafe byte[]? Query(SafeFileHandle device, uint code, ReadOnlySpan<byte> input, int outputSize)
    {
        // Tampon mis à zéro : un pilote qui répond trop court ne laisse que des zéros, jamais des données aléatoires.
        var output = new byte[outputSize];
        uint returned;
        fixed (byte* source = input)
        fixed (byte* destination = output)
        {
            if (!DeviceIoControl(device, code, source, (uint)input.Length, destination, (uint)outputSize, out returned, 0))
            {
                return null;
            }
        }

        return output.AsSpan(0, (int)Math.Min(returned, (uint)outputSize)).ToArray();
    }

    /// <summary>Nom du mode de gestion de l'alimentation actif, dans la langue de Windows.</summary>
    public static unsafe string? ActivePowerPlanName()
    {
        Guid* scheme = null;
        if (PowerGetActiveScheme(0, &scheme) != 0 || scheme is null)
        {
            return null;
        }

        try
        {
            var buffer = new char[512];
            var size = (uint)(buffer.Length * sizeof(char));
            fixed (char* pointer = buffer)
            {
                if (PowerReadFriendlyName(0, scheme, null, null, (byte*)pointer, ref size) != 0)
                {
                    return null;
                }
            }

            return UntilNull(buffer);
        }
        finally
        {
            _ = LocalFree(scheme);
        }
    }

    /// <summary>Emplacement du programme d'un processus, ou <c>null</c> si Windows ne le donne pas.</summary>
    public static unsafe string? ProcessPath(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process.IsInvalid)
        {
            return null;
        }

        var buffer = new char[32_768];
        var length = (uint)buffer.Length;
        fixed (char* pointer = buffer)
        {
            return QueryFullProcessImageName(process, 0, pointer, ref length) && length > 0
                ? new string(pointer, 0, (int)length)
                : null;
        }
    }

    public static string? UntilNull(ReadOnlySpan<char> buffer)
    {
        var end = buffer.IndexOf('\0');
        var text = (end < 0 ? buffer : buffer[..end]).Trim();
        return text.IsEmpty ? null : text.ToString();
    }
}
