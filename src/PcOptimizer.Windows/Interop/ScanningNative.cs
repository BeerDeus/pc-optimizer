using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcOptimizer.Windows.Interop;

/// <summary>Fonctions Win32 propres à l'analyse de disque.</summary>
internal static partial class ScanningNative
{
    public const uint FileListDirectory = 0x1;

    public const int FileIdBothDirectoryInfo = 10;
    public const int FileIdBothDirectoryRestartInfo = 11;
    public const int FileFullDirectoryInfo = 14;
    public const int FileFullDirectoryRestartInfo = 15;

    public const int ErrorInvalidFunction = 1;
    public const int ErrorNoMoreFiles = 18;
    public const int ErrorInvalidLevel = 124;

    /// <summary>PHCM_EXPOSE_PLACEHOLDERS : les attributs et tags OneDrive sont montrés tels quels.</summary>
    public const sbyte ExposePlaceholders = 2;

    public const int FindExInfoBasic = 1;
    public const int FindExSearchNameMatch = 0;
    public const uint FindFirstExLargeFetch = 2;
    public const uint InvalidFileSize = 0xFFFF_FFFF;
    public const nint InvalidHandle = -1;

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct FindData
    {
        public uint Attributes;
        public uint CreationLow;
        public uint CreationHigh;
        public uint AccessLow;
        public uint AccessHigh;
        public uint WriteLow;
        public uint WriteHigh;
        public uint SizeHigh;
        public uint SizeLow;

        /// <summary>Tag de reparse, si l'attribut correspondant est présent.</summary>
        public uint ReparseTag;
        public uint Reserved;
        public fixed char Name[260];
        public fixed char AlternateName[14];
    }

    /// <summary>Renvoie le mode précédent, ou une valeur négative en cas d'échec.</summary>
    [LibraryImport("ntdll.dll")]
    public static partial sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static unsafe partial nint FindFirstFileEx(
        string pattern, int infoLevel, FindData* data, int searchOperation, nint filter, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextFileW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool FindNextFile(nint search, FindData* data);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint search);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetCompressedFileSize(string path, out uint sizeHigh);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHParseDisplayName(string name, nint bindContext, out nint itemList, uint attributesIn, out uint attributesOut);

    [LibraryImport("shell32.dll")]
    public static partial int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);

    /// <summary>Attributs et tag lus sur le handle lui-même, donc sur l'objet réellement ouvert.</summary>
    public static unsafe FileNative.AttributeTagInformation? ReadAttributes(SafeFileHandle handle)
    {
        FileNative.AttributeTagInformation info;
        return FileNative.GetFileInformationByHandleEx(
            handle, FileNative.FileAttributeTagInfo, &info, (uint)sizeof(FileNative.AttributeTagInformation))
            ? info
            : null;
    }
}
