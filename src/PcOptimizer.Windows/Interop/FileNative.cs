using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcOptimizer.Windows.Interop;

/// <summary>Fonctions Win32 sur les fichiers, partagées par tous les domaines.</summary>
internal static partial class FileNative
{
    public const uint Delete = 0x0001_0000;
    public const uint GenericRead = 0x8000_0000;
    public const uint FileReadAttributes = 0x80;

    public const uint ShareNone = 0;
    public const uint ShareRead = 1;
    public const uint ShareAll = 7;

    public const uint OpenExisting = 3;

    public const uint FlagBackupSemantics = 0x0200_0000;
    public const uint FlagOpenReparsePoint = 0x0020_0000;
    public const uint FlagOpenNoRecall = 0x0010_0000;
    public const uint FlagSequentialScan = 0x0800_0000;

    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;
    public const int ErrorAccessDenied = 5;
    public const int ErrorNotSupported = 50;
    public const int ErrorSharingViolation = 32;
    public const int ErrorInvalidParameter = 87;
    public const int ErrorDirectoryNotEmpty = 145;

    public const int FileDispositionInfo = 4;
    public const int FileAttributeTagInfo = 9;
    public const int FileIdInfo = 18;
    public const int FileDispositionInfoEx = 21;

    public const uint DispositionDelete = 0x1;
    public const uint DispositionPosixSemantics = 0x2;
    public const uint DispositionIgnoreReadOnly = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    public struct ByHandleFileInformation
    {
        public uint Attributes;
        public uint CreationLow;
        public uint CreationHigh;
        public uint AccessLow;
        public uint AccessHigh;
        public uint WriteLow;
        public uint WriteHigh;
        public uint VolumeSerial;
        public uint SizeHigh;
        public uint SizeLow;
        public uint LinkCount;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AttributeTagInformation
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    public static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, void* buffer, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, void* buffer, uint size);

    /// <summary>Chemin DOS réel du handle (« \\?\C:\… »), ou <c>null</c> si illisible.</summary>
    public static unsafe string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[512];
        while (true)
        {
            uint length;
            fixed (char* pointer = buffer)
            {
                length = GetFinalPathNameByHandle(handle, pointer, (uint)buffer.Length, 0);
            }

            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            buffer = new char[length + 1];
        }
    }
}
