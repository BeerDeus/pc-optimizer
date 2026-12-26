using System.Runtime.InteropServices;

namespace PcOptimizer.Windows.Interop;

internal static partial class CleaningNative
{
    public const uint InvalidFileSize = 0xFFFF_FFFF;

    /// <summary>Sans confirmation, sans fenêtre d'avancement, sans son.</summary>
    public const uint EmptyRecycleBinSilently = 0x1 | 0x2 | 0x4;

    [StructLayout(LayoutKind.Sequential)]
    public struct RecycleBinInfo
    {
        public uint StructureSize;
        public long Bytes;
        public long Items;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetCompressedFileSize(string path, out uint high);

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int QueryRecycleBin(string root, ref RecycleBinInfo info);

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int EmptyRecycleBin(nint window, string root, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetSystemPowerStatus(out PowerStatus status);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetOEMCP();
}

/// <summary>Lecture d'une propriété booléenne par automation, sans dépendre d'une définition d'interface COM.</summary>
internal static unsafe partial class AutomationNative
{
    private const uint InProcessServer = 0x1;
    private const ushort PropertyGet = 0x2;
    private const ushort BooleanVariant = 11;
    private const uint UserDefaultLocale = 0x400;

    private static readonly Guid DispatchInterface = new("00020400-0000-0000-C000-000000000046");

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatchParameters
    {
        public nint Arguments;
        public nint NamedArguments;
        public uint ArgumentCount;
        public uint NamedArgumentCount;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public short Boolean;
    }

    /// <returns><c>null</c> si le composant ou la propriété est indisponible.</returns>
    public static bool? ReadBoolean(Guid componentClass, string property)
    {
        var initialized = CoInitializeEx(0, 0) >= 0;
        try
        {
            if (CoCreateInstance(in componentClass, 0, InProcessServer, in DispatchInterface, out var instance) < 0)
            {
                return null;
            }

            var methods = *(void***)instance;
            try
            {
                return Read(instance, methods, property);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)methods[2])(instance);
            }
        }
        finally
        {
            if (initialized)
            {
                CoUninitialize();
            }
        }
    }

    private static bool? Read(nint instance, void** methods, string property)
    {
        var none = Guid.Empty;
        int id;
        fixed (char* name = property)
        {
            // IDispatch::GetIDsOfNames
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, char**, uint, uint, int*, int>)methods[5])(
                instance, &none, &name, 1, UserDefaultLocale, &id) < 0)
            {
                return null;
            }
        }

        DispatchParameters parameters = default;
        Variant result = default;

        // IDispatch::Invoke. Un booléen ne réserve rien : pas de VariantClear nécessaire.
        var code = ((delegate* unmanaged[Stdcall]<nint, int, Guid*, uint, ushort, DispatchParameters*, Variant*, void*, uint*, int>)methods[6])(
            instance, id, &none, UserDefaultLocale, PropertyGet, &parameters, &result, null, null);
        return code >= 0 && result.Type == BooleanVariant ? result.Boolean != 0 : null;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint model);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid componentClass, nint outer, uint context, in Guid interfaceId, out nint instance);
}
