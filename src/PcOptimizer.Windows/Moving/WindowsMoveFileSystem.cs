using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Moving;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Moving;

/// <summary>Opérations réelles du déplacement. Aucune décision ici : chaque méthode réussit entièrement ou le dit.</summary>
public sealed unsafe class WindowsMoveFileSystem : IMoveFileSystem
{
    private const uint CopiedAttributes = (uint)(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
        | FileAttributes.Archive | FileAttributes.NotContentIndexed);

    public MoveEntry? Find(string path)
    {
        try
        {
            using var entry = PinnedEntry.Open(path, PinOptions.None);
            var found = WindowsPinnedItem.ToEntry(entry);
            return found.IsLink && found.IsDirectory ? found with { LinkTarget = ReadTarget(path) } : found;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var error = MoveErrors.From(e, path);
            return error.Kind == MoveErrorKind.NotFound ? null : throw error;
        }
    }

    public IReadOnlyList<MoveEntry> List(string directory)
    {
        var entries = new List<MoveEntry>();
        MoveNative.FindData data;
        var pattern = ExtendedPath.Add(directory).TrimEnd('\\') + @"\*";
        var find = MoveNative.FindFirstFileEx(pattern, MoveNative.FindExInfoBasic, &data, 0, 0, MoveNative.FindFirstExLargeFetch);
        if (find == -1)
        {
            var error = Marshal.GetLastPInvokeError();

            // Une racine de disque vide n'a même pas « . » et « .. ».
            return error == FileNative.ErrorFileNotFound ? entries : throw MoveErrors.From(error, directory);
        }

        try
        {
            do
            {
                var name = new string(data.Name);
                if (name is not ("." or ".."))
                {
                    entries.Add(WindowsPinnedItem.Describe(
                        name,
                        (FileAttributes)data.Attributes,
                        data.ReparseTag,
                        ((long)data.SizeHigh << 32) | data.SizeLow,
                        PinnedEntry.ToDate(data.WriteHigh, data.WriteLow)));
                }
            }
            while (MoveNative.FindNextFile(find, &data));

            var end = Marshal.GetLastPInvokeError();
            return end == MoveNative.ErrorNoMoreFiles ? entries : throw MoveErrors.From(end, directory);
        }
        finally
        {
            MoveNative.FindClose(find);
        }
    }

    public MoveVolume? GetVolume(string path)
    {
        var root = new char[1024];
        var format = new char[64];
        uint serial, sectors, sectorSize, freeClusters, clusters;
        ulong available;
        string name;
        fixed (char* pointer = root)
        {
            if (!MoveNative.GetVolumePathName(path, pointer, (uint)root.Length))
            {
                return null;
            }

            name = new string(pointer);
        }

        fixed (char* pointer = format)
        {
            if (!MoveNative.GetVolumeInformation(name, null, 0, &serial, null, null, pointer, (uint)format.Length))
            {
                return null;
            }

            return new()
            {
                Root = name,
                Serial = $"{serial >> 16:X4}-{serial & 0xFFFF:X4}",
                FileSystem = new string(pointer),
                FreeBytes = MoveNative.GetDiskFreeSpaceEx(name, &available, null, null) ? (long)Math.Min(available, long.MaxValue) : null,
                ClusterSize = MoveNative.GetDiskFreeSpace(name, &sectors, &sectorSize, &freeClusters, &clusters)
                    ? (int)Math.Clamp((long)sectors * sectorSize, 1, int.MaxValue)
                    : 4096,
                Kind = MoveNative.GetDriveType(name) switch
                {
                    2 => VolumeKind.Removable,
                    3 => VolumeKind.Fixed,
                    4 => VolumeKind.Network,
                    5 => VolumeKind.Optical,
                    6 => VolumeKind.Ram,
                    _ => VolumeKind.Unknown,
                },
            };
        }
    }

    public MoveAccess Probe(string path)
    {
        try
        {
            using var look = PinnedEntry.Open(path, PinOptions.None);
            using var entry = PinnedEntry.Open(path, look.IsDirectory
                ? PinOptions.ForDeletion
                : PinOptions.ForDeletion | PinOptions.ReadContent | PinOptions.DenyWrites);
            MoveNative.StandardInformation standard;
            var known = FileNative.GetFileInformationByHandleEx(
                entry.Handle, MoveNative.FileStandardInfo, &standard, (uint)sizeof(MoveNative.StandardInformation));
            return new()
            {
                LinkCount = (int)entry.LinkCount,
                AllocatedSize = known ? standard.AllocationSize : null,
                AlternateStreamBytes = WindowsPinnedItem.AlternateStreams(entry.Handle, path).Sum(s => s.Size),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new() { Problem = MoveErrors.From(e, path).Kind };
        }
    }

    public bool CanCreateIn(string directory)
    {
        using var handle = FileNative.CreateFile(
            ExtendedPath.Add(directory),
            MoveNative.FileAddFile | MoveNative.FileAddSubdirectory,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics,
            0);
        return !handle.IsInvalid;
    }

    public IPinnedItem Open(string path, PinMode mode) => MoveErrors.RetryWhileBusy(() => WindowsPinnedItem.Open(path, mode));

    public void CreateDirectory(string path)
    {
        if (!MoveNative.CreateDirectory(ExtendedPath.Add(path), 0))
        {
            throw MoveErrors.From(Marshal.GetLastPInvokeError(), path);
        }
    }

    public void WriteNewFile(string path, ReadOnlySpan<byte> content)
    {
        using var handle = OpenForWrite(path, MoveNative.CreateNew, MoveNative.FlagWriteThrough);
        try
        {
            RandomAccess.Write(handle, content, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw MoveErrors.From(e, path);
        }

        Flush(handle, path);
    }

    /// <summary>
    /// CopyFileEx plutôt qu'une copie maison : flux alternatifs et attributs étendus compris, vitesse native. Rien ne lui
    /// est cru sur parole : le moteur relit ensuite contenu et flux des deux côtés.
    /// </summary>
    public void CopyFile(IPinnedItem source, string destination, Action<long>? bytesCopied, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var pinned = (WindowsPinnedItem)source;
        cancellationToken.ThrowIfCancellationRequested();
        var context = new CopyContext(bytesCopied, cancellationToken);
        var pointerToContext = GCHandle.Alloc(context);
        try
        {
            if (!MoveNative.CopyFileEx(
                ExtendedPath.Add(source.FinalPath),
                ExtendedPath.Add(destination),
                &OnProgress,
                GCHandle.ToIntPtr(pointerToContext),
                null,
                MoveNative.CopyFailIfExists | MoveNative.CopySymlink))
            {
                var error = Marshal.GetLastPInvokeError();
                context.Failure?.Throw();
                throw error == MoveNative.ErrorRequestAborted && cancellationToken.IsCancellationRequested
                    ? new OperationCanceledException(cancellationToken)
                    : MoveErrors.From(error, error is MoveNative.ErrorDiskFull or MoveNative.ErrorFileExists ? destination : source.FinalPath);
            }
        }
        finally
        {
            pointerToContext.Free();
        }

        // Demande arrivée au tout dernier rappel : la copie est entière, mais personne ne l'attend plus.
        context.Failure?.Throw();
        cancellationToken.ThrowIfCancellationRequested();
        CompleteCopy(pinned, destination);
    }

    public void CopyDirectoryMetadata(string source, string destination)
    {
        using var origin = MoveErrors.Translate(source, () => PinnedEntry.Open(source, PinOptions.None));

        // Ouvert avant de poser les droits : ceux-ci peuvent nous interdire l'écriture.
        using var target = FileNative.CreateFile(
            ExtendedPath.Add(destination),
            MoveNative.FileWriteAttributes,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics | FileNative.FlagOpenReparsePoint,
            0);
        if (target.IsInvalid)
        {
            throw MoveErrors.From(Marshal.GetLastPInvokeError(), destination);
        }

        CopyExplicitAccess(source, destination, isDirectory: true);
        CopyBasicInformation(origin.Handle, source, target, destination);
    }

    public void Rename(string source, string destination)
    {
        MoveErrors.RetryWhileBusy(() =>
        {
            // Ni REPLACE_EXISTING ni COPY_ALLOWED : atomique, sur le même volume, jamais d'écrasement.
            if (MoveNative.MoveFileEx(ExtendedPath.Add(source), ExtendedPath.Add(destination), MoveNative.MoveWriteThrough))
            {
                return true;
            }

            var error = Marshal.GetLastPInvokeError();
            throw error == FileNative.ErrorAccessDenied && Find(destination) is not null
                ? MoveErrors.From(MoveNative.ErrorAlreadyExists, destination)
                : MoveErrors.From(error, source);
        });
        FlushDirectory(Path.GetDirectoryName(destination));
    }

    public void SetJunction(string emptyDirectory, string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);

        // En-tête (8) + REPARSE_DATA_BUFFER.MountPointReparseBuffer (8) + deux noms terminés par zéro.
        var pathLength = substitute.Length + 2 + print.Length + 2;
        var buffer = new byte[16 + pathLength];
        BitConverter.TryWriteBytes(buffer.AsSpan(0), MoveNative.ReparseTagMountPoint);
        BitConverter.TryWriteBytes(buffer.AsSpan(4), checked((ushort)(8 + pathLength)));
        BitConverter.TryWriteBytes(buffer.AsSpan(8), (ushort)0);
        BitConverter.TryWriteBytes(buffer.AsSpan(10), checked((ushort)substitute.Length));
        BitConverter.TryWriteBytes(buffer.AsSpan(12), checked((ushort)(substitute.Length + 2)));
        BitConverter.TryWriteBytes(buffer.AsSpan(14), checked((ushort)print.Length));
        substitute.CopyTo(buffer, 16);
        print.CopyTo(buffer, 16 + substitute.Length + 2);

        using var handle = OpenForWrite(
            emptyDirectory, FileNative.OpenExisting, FileNative.FlagBackupSemantics | FileNative.FlagOpenReparsePoint);
        uint returned;
        fixed (byte* pointer = buffer)
        {
            // Windows refuse lui-même si le dossier n'est pas vide.
            if (!MoveNative.DeviceIoControl(
                handle, MoveNative.FsctlSetReparsePoint, pointer, (uint)buffer.Length, null, 0, &returned, 0))
            {
                throw MoveErrors.From(Marshal.GetLastPInvokeError(), emptyDirectory);
            }
        }

        // Facultatif, comme pour un renommage : la reprise regarde si le lien existe vraiment.
        MoveNative.FlushFileBuffers(handle);
    }

    private sealed class CopyContext(Action<long>? copied, CancellationToken cancellationToken)
    {
        private long _seen;

        public System.Runtime.ExceptionServices.ExceptionDispatchInfo? Failure { get; private set; }

        public uint Report(long transferred)
        {
            try
            {
                copied?.Invoke(transferred - _seen);
                _seen = transferred;
                return cancellationToken.IsCancellationRequested ? MoveNative.ProgressCancel : MoveNative.ProgressContinue;
            }
            catch (Exception e)
            {
                // Une exception ne peut pas traverser du code natif : elle est relancée au retour de CopyFileEx.
                Failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                return MoveNative.ProgressCancel;
            }
        }
    }

    [UnmanagedCallersOnly]
    private static uint OnProgress(
        long total, long transferred, long streamSize, long streamTransferred, uint stream, uint reason, nint source, nint destination, nint data) =>
        ((CopyContext)GCHandle.FromIntPtr(data).Target!).Report(transferred);

    /// <summary>Droits explicites, dates et attributs, puis écriture physique de tout le fichier.</summary>
    private static void CompleteCopy(WindowsPinnedItem source, string destination)
    {
        // Un fichier en lecture seule ne pourrait pas être ouvert pour vider ses tampons : l'attribut est remis à la fin.
        MoveErrors.Translate(destination, () =>
        {
            File.SetAttributes(ExtendedPath.Add(destination), FileAttributes.Normal);
            return true;
        });
        foreach (var (name, _) in WindowsPinnedItem.AlternateStreams(source.Handle, source.FinalPath))
        {
            using var stream = WindowsPinnedItem.OpenStream(destination, name, MoveNative.GenericWrite);
            Flush(stream, destination);
        }

        // Ouvert avant de poser les droits : ceux-ci peuvent nous interdire l'écriture.
        using var handle = OpenForWrite(destination, FileNative.OpenExisting, FileNative.FlagOpenReparsePoint);
        CopyExplicitAccess(source.FinalPath, destination, isDirectory: false);
        CopyBasicInformation(source.Handle, source.FinalPath, handle, destination);
        Flush(handle, destination);
    }

    private static SafeFileHandle OpenForWrite(string path, uint disposition, uint flags)
    {
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(path), MoveNative.GenericWrite, FileNative.ShareAll, 0, disposition, flags, 0);
        if (!handle.IsInvalid)
        {
            return handle;
        }

        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw MoveErrors.From(error, path);
    }

    private static void Flush(SafeFileHandle handle, string path)
    {
        if (!MoveNative.FlushFileBuffers(handle))
        {
            throw MoveErrors.From(Marshal.GetLastPInvokeError(), path);
        }
    }

    private static void FlushDirectory(string? path)
    {
        if (path is null)
        {
            return;
        }

        // Facultatif : si le disque perdait ce renommage dans une coupure, la reprise le verrait et le referait.
        using var handle = FileNative.CreateFile(
            ExtendedPath.Add(path), MoveNative.GenericWrite, FileNative.ShareAll, 0, FileNative.OpenExisting, FileNative.FlagBackupSemantics, 0);
        if (!handle.IsInvalid)
        {
            MoveNative.FlushFileBuffers(handle);
        }
    }

    private static void CopyBasicInformation(SafeFileHandle source, string sourcePath, SafeFileHandle destination, string destinationPath)
    {
        MoveNative.BasicInformation info;
        if (!FileNative.GetFileInformationByHandleEx(
            source, MoveNative.FileBasicInfo, &info, (uint)sizeof(MoveNative.BasicInformation)))
        {
            throw MoveErrors.From(Marshal.GetLastPInvokeError(), sourcePath);
        }

        info.Change = 0;
        info.Attributes &= CopiedAttributes;
        if (info.Attributes == 0)
        {
            // Zéro voudrait dire « ne rien changer ».
            info.Attributes = (uint)FileAttributes.Normal;
        }

        if (!FileNative.SetFileInformationByHandle(
            destination, MoveNative.FileBasicInfo, &info, (uint)sizeof(MoveNative.BasicInformation)))
        {
            throw MoveErrors.From(Marshal.GetLastPInvokeError(), destinationPath);
        }
    }

    /// <summary>
    /// Reporte seulement les droits posés sur cet élément : ceux hérités du dossier parent viennent du nouveau parent,
    /// comme pour tout fichier créé à cet endroit.
    /// </summary>
    private static void CopyExplicitAccess(string source, string destination, bool isDirectory)
    {
        var bytes = MoveErrors.Translate(source, () => isDirectory
            ? new DirectoryInfo(ExtendedPath.Add(source)).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm()
            : new FileInfo(ExtendedPath.Add(source)).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm());
        var descriptor = new RawSecurityDescriptor(bytes, 0);
        if (descriptor.DiscretionaryAcl is not { } access)
        {
            return;
        }

        for (var i = access.Count - 1; i >= 0; i--)
        {
            if ((access[i].AceFlags & AceFlags.Inherited) != 0)
            {
                access.RemoveAce(i);
            }
        }

        var isProtected = descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected);
        if (access.Count == 0 && !isProtected)
        {
            return;
        }

        var dacl = new byte[access.BinaryLength];
        access.GetBinaryForm(dacl, 0);
        fixed (byte* pointer = dacl)
        {
            var error = MoveNative.SetNamedSecurityInfo(
                ExtendedPath.Add(destination),
                MoveNative.SeFileObject,
                MoveNative.DaclSecurityInformation | (isProtected ? MoveNative.ProtectedDacl : MoveNative.UnprotectedDacl),
                0,
                0,
                pointer,
                0);
            if (error != 0)
            {
                throw MoveErrors.From(error, destination);
            }
        }
    }

    private static string? ReadTarget(string path)
    {
        try
        {
            return new DirectoryInfo(ExtendedPath.Add(path)).LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Cible illisible : le moteur ne reconnaîtra pas ce lien comme le sien et n'y touchera pas.
            return null;
        }
    }
}
