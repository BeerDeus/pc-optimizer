using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcOptimizer.Windows.Interop;

/// <summary>Fonctions Win32 propres au déplacement : copie, renommage, junctions, volumes, droits, programmes ouverts.</summary>
internal static unsafe partial class MoveNative
{
    public const uint GenericWrite = 0x4000_0000;
    public const uint FileAddFile = 0x2;
    public const uint FileAddSubdirectory = 0x4;
    public const uint FileWriteAttributes = 0x100;
    public const uint CreateNew = 1;
    public const uint FlagWriteThrough = 0x8000_0000;
    public const uint FlagNoBuffering = 0x2000_0000;

    public const uint CopyFailIfExists = 0x1;
    public const uint CopySymlink = 0x800;
    public const uint ProgressContinue = 0;
    public const uint ProgressCancel = 1;

    public const uint MoveWriteThrough = 0x8;

    public const int FileBasicInfo = 0;
    public const int FileStandardInfo = 1;
    public const int FileStreamInfo = 7;

    public const int FindExInfoBasic = 1;
    public const uint FindFirstExLargeFetch = 2;

    public const uint FsctlSetReparsePoint = 0x0009_00A4;
    public const uint ReparseTagMountPoint = 0xA000_0003;

    public const int SeFileObject = 1;
    public const uint DaclSecurityInformation = 0x4;
    public const uint ProtectedDacl = 0x8000_0000;
    public const uint UnprotectedDacl = 0x2000_0000;

    public const int ErrorInvalidFunction = 1;
    public const int ErrorNoMoreFiles = 18;
    public const int ErrorNotReady = 21;
    public const int ErrorLockViolation = 33;
    public const int ErrorHandleEof = 38;
    public const int ErrorHandleDiskFull = 39;
    public const int ErrorFileExists = 80;
    public const int ErrorDiskFull = 112;
    public const int ErrorInsufficientBuffer = 122;
    public const int ErrorAlreadyExists = 183;
    public const int ErrorMoreData = 234;
    public const int ErrorRequestAborted = 1235;
    public const int ErrorUserMappedFile = 1224;

    [StructLayout(LayoutKind.Sequential)]
    public struct BasicInformation
    {
        public long Creation;
        public long LastAccess;
        public long LastWrite;
        public long Change;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StandardInformation
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint LinkCount;
        public byte DeletePending;
        public byte Directory;
    }

    /// <summary>En-tête de FILE_STREAM_INFO ; le nom suit immédiatement.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StreamInformation
    {
        public uint NextEntryOffset;
        public uint NameLength;
        public long Size;
        public long AllocationSize;
    }

    // Les dates sont en deux moitiés : un champ 64 bits décalerait toute la structure.
    [StructLayout(LayoutKind.Sequential)]
    public struct FindData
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
        public uint ReparseTag;
        public uint Reserved;
        public fixed char Name[260];
        public fixed char ShortName[14];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RestartManagerProcess
    {
        public uint ProcessId;
        public uint StartLow;
        public uint StartHigh;
        public fixed char ApplicationName[256];
        public fixed char ServiceName[64];
        public int ApplicationType;
        public uint Status;
        public uint SessionId;
        public int Restartable;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindFirstFileEx(string name, int infoLevel, FindData* data, int searchOperation, nint filter, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextFileW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextFile(nint find, FindData* data);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint find);

    [LibraryImport("kernel32.dll", EntryPoint = "CopyFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CopyFileEx(
        string source,
        string destination,
        delegate* unmanaged<long, long, long, long, uint, uint, nint, nint, nint, uint> progress,
        nint data,
        int* cancel,
        uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MoveFileEx(string source, string destination, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateDirectory(string path, nint security);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FlushFileBuffers(SafeFileHandle file);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(
        SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, uint* returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumePathName(string path, char* root, uint length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeInformation(
        string root, char* label, uint labelLength, uint* serial, uint* maxComponent, uint* flags, char* format, uint formatLength);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceEx(string root, ulong* available, ulong* total, ulong* free);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpace(string root, uint* sectorsPerCluster, uint* bytesPerSector, uint* freeClusters, uint* clusters);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetDriveType(string root);

    [LibraryImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetNamedSecurityInfo(
        string path, int objectType, uint information, nint owner, nint group, byte* dacl, nint sacl);

    [LibraryImport("advapi32.dll")]
    public static partial int RegFlushKey(SafeRegistryHandle key);

    [LibraryImport("shell32.dll")]
    public static partial int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHSetKnownFolderPath(in Guid folder, uint flags, nint token, string path);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmStartSession(uint* session, uint flags, char* key);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmEndSession(uint session);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmRegisterResources(
        uint session, uint fileCount, char** files, uint applicationCount, void* applications, uint serviceCount, char** services);

    [LibraryImport("rstrtmgr.dll")]
    public static partial int RmGetList(uint session, uint* needed, uint* count, RestartManagerProcess* processes, uint* rebootReasons);
}
