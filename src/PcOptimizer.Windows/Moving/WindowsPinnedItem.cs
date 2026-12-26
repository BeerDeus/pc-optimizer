using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Moving;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Moving;

/// <summary><see cref="PinnedEntry"/> vu par le moteur de déplacement, avec empreinte de tous les flux.</summary>
internal sealed unsafe class WindowsPinnedItem : IPinnedItem
{
    private const int BufferSize = 1024 * 1024;

    // Lecture sans cache : adresse, taille et position doivent être alignées sur le secteur. 4 Ko au plus en pratique.
    private const int Alignment = 64 * 1024;

    private readonly PinnedEntry _entry;
    private readonly SafeFileHandle? _fromDisk;
    private readonly bool _canDelete;
    private readonly bool _wantsDisk;

    private WindowsPinnedItem(PinnedEntry entry, SafeFileHandle? fromDisk, PinMode mode)
    {
        _entry = entry;
        _fromDisk = fromDisk;
        _canDelete = mode == PinMode.Delete;
        _wantsDisk = mode == PinMode.ReadFromDisk;
        Entry = ToEntry(entry);
    }

    public MoveEntry Entry { get; }

    public string FinalPath => _entry.FinalPath;

    public string Identity => $"{_entry.VolumeSerial:X8}:{_entry.FileId:X16}";

    public bool IsReadFromDisk { get; private set; }

    internal SafeFileHandle Handle => _entry.Handle;

    public static WindowsPinnedItem Open(string path, PinMode mode)
    {
        var attributes = MoveErrors.Translate(path, () =>
        {
            using var look = PinnedEntry.Open(path, PinOptions.None);
            return look.Attributes;
        });

        // Un dossier est souvent ouvert ailleurs (Explorateur, antivirus) sans que cela gêne sa suppression.
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        var options = (mode, isDirectory) switch
        {
            (PinMode.Delete, true) => PinOptions.ForDeletion,
            (PinMode.Delete, false) => PinOptions.ReadContent | PinOptions.Exclusive | PinOptions.ForDeletion,
            (_, true) => PinOptions.None,
            _ => PinOptions.ReadContent | PinOptions.DenyWrites,
        };
        var entry = MoveErrors.Translate(path, () => PinnedEntry.Open(path, options));
        SafeFileHandle? fromDisk = null;
        try
        {
            if (entry.IsDirectory != isDirectory)
            {
                throw new MoveIOException(MoveErrorKind.Other, path, "L'élément a été remplacé pendant l'opération : " + path);
            }

            if (mode == PinMode.ReadFromDisk && !isDirectory)
            {
                fromDisk = OpenUnbuffered(entry);
            }

            return new(entry, fromDisk, mode);
        }
        catch
        {
            fromDisk?.Dispose();
            entry.Dispose();
            throw;
        }
    }

    public static MoveEntry ToEntry(PinnedEntry entry)
    {
        var separator = entry.FinalPath.LastIndexOf('\\');
        return Describe(
            separator < 0 ? entry.FinalPath : entry.FinalPath[(separator + 1)..], entry.Attributes, entry.ReparseTag, entry.Size, entry.LastWriteUtc);
    }

    public static MoveEntry Describe(string name, FileAttributes attributes, uint reparseTag, long size, DateTime lastWriteUtc)
    {
        const uint nameSurrogate = 0x2000_0000;

        // IO_REPARSE_TAG_CLOUD et ses variantes _1 à _F.
        const uint cloudMask = 0xFFFF_0FFF;
        const uint cloudTag = 0x9000_001A;

        // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS, PINNED, UNPINNED : posés par OneDrive et équivalents, visibles même
        // quand Windows cache la balise aux programmes ordinaires.
        const FileAttributes cloudAttributes = (FileAttributes)(0x0004_0000 | 0x0040_0000 | 0x0008_0000 | 0x0010_0000);

        var isReparse = attributes.HasFlag(FileAttributes.ReparsePoint);
        var isLink = isReparse && (reparseTag & nameSurrogate) != 0;
        var isCloud = !isLink && ((isReparse && (reparseTag & cloudMask) == cloudTag)
            || (attributes & (cloudAttributes | FileAttributes.Offline)) != 0);
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        return new()
        {
            Name = name,
            IsDirectory = isDirectory,
            Size = isDirectory ? 0 : size,
            LastWriteUtc = lastWriteUtc,
            IsLink = isLink,
            IsCloud = isCloud,
            IsSpecial = isReparse && !isLink && !isCloud,
            IsEncrypted = attributes.HasFlag(FileAttributes.Encrypted),
        };
    }

    public FileFingerprint ComputeFingerprint(Action<long>? bytesRead, CancellationToken cancellationToken) =>
        MoveErrors.Translate(FinalPath, () =>
        {
            var buffer = (byte*)NativeMemory.AlignedAlloc(BufferSize, Alignment);
            try
            {
                var (size, hash) = Hash(_fromDisk ?? _entry.Handle, buffer, bytesRead, cancellationToken);
                IsReadFromDisk = _fromDisk is not null;
                Dictionary<string, string>? streams = null;
                foreach (var (name, _) in AlternateStreams(_entry.Handle, FinalPath))
                {
                    using var stream = OpenStreamForReading(name);
                    (streams ??= new(StringComparer.OrdinalIgnoreCase))[name] = Hash(stream, buffer, null, cancellationToken).Hash;
                }

                return new FileFingerprint(size, hash, streams);
            }
            finally
            {
                NativeMemory.AlignedFree(buffer);
            }
        });

    public void Delete()
    {
        if (!_canDelete)
        {
            throw new InvalidOperationException("Élément ouvert sans droit de suppression.");
        }

        MoveErrors.Translate(FinalPath, () =>
        {
            _entry.Delete();
            return true;
        });
    }

    public void Dispose()
    {
        _fromDisk?.Dispose();
        _entry.Dispose();
    }

    /// <summary>Flux alternatifs de données, sous la forme « :nom:$DATA », avec leur taille.</summary>
    public static List<(string Name, long Size)> AlternateStreams(SafeFileHandle handle, string path)
    {
        var streams = new List<(string, long)>();
        for (var size = 4096; ; size *= 2)
        {
            // Mémoire native : la structure exige un alignement de 8 octets.
            var buffer = (byte*)NativeMemory.AlignedAlloc((nuint)size, 16);
            try
            {
                if (!FileNative.GetFileInformationByHandleEx(handle, MoveNative.FileStreamInfo, buffer, (uint)size))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error is MoveNative.ErrorMoreData or MoveNative.ErrorInsufficientBuffer && size < 64 * 1024 * 1024)
                    {
                        continue;
                    }

                    // Fin immédiate : aucun flux. Les autres codes viennent d'un disque source (exFAT, FAT32) qui n'en gère pas.
                    return error is MoveNative.ErrorHandleEof or MoveNative.ErrorInvalidFunction
                        or FileNative.ErrorInvalidParameter or FileNative.ErrorNotSupported
                        ? streams
                        : throw MoveErrors.From(error, path);
                }

                for (var current = buffer; ;)
                {
                    var info = (MoveNative.StreamInformation*)current;
                    var name = new string((char*)(current + sizeof(MoveNative.StreamInformation)), 0, (int)(info->NameLength / sizeof(char)));
                    if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase))
                    {
                        streams.Add((name, info->Size));
                    }

                    if (info->NextEntryOffset == 0)
                    {
                        return streams;
                    }

                    current += info->NextEntryOffset;
                }
            }
            finally
            {
                NativeMemory.AlignedFree(buffer);
            }
        }
    }

    private SafeFileHandle OpenStreamForReading(string name)
    {
        if (_wantsDisk)
        {
            try
            {
                return OpenStream(FinalPath, name, FileNative.GenericRead, MoveNative.FlagNoBuffering);
            }
            catch (MoveIOException e) when (e.Kind == MoveErrorKind.Other)
            {
                // Lecture directe refusée pour ce flux : elle se fait par la mémoire de Windows, et on le dit.
                IsReadFromDisk = false;
            }
        }

        return OpenStream(FinalPath, name, FileNative.GenericRead);
    }

    public static SafeFileHandle OpenStream(string path, string stream, uint access, uint extraFlags = 0)
    {
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(path) + stream,
            access,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagOpenNoRecall | FileNative.FlagSequentialScan | extraFlags,
            0);
        if (!handle.IsInvalid)
        {
            return handle;
        }

        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw MoveErrors.From(error, path + stream);
    }

    private static (long Size, string Hash) Hash(
        SafeFileHandle handle, byte* buffer, Action<long>? bytesRead, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long offset = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var span = new Span<byte>(buffer, BufferSize);
            var read = RandomAccess.Read(handle, span, offset);
            hash.AppendData(span[..read]);
            offset += read;
            bytesRead?.Invoke(read);

            // Une lecture incomplète est la fin du fichier ; relire à une position non alignée échouerait sans cache.
            if (read < BufferSize)
            {
                return (offset, Convert.ToHexStringLower(hash.GetHashAndReset()));
            }
        }
    }

    /// <summary>
    /// Second handle sur le même fichier, déjà tenu contre toute modification : la relecture vient du disque et non de la
    /// mémoire de Windows, sinon elle ne prouverait rien sur ce qui a été écrit.
    /// </summary>
    private static SafeFileHandle? OpenUnbuffered(PinnedEntry entry)
    {
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(entry.FinalPath),
            FileNative.GenericRead,
            FileNative.ShareRead,
            0,
            FileNative.OpenExisting,
            MoveNative.FlagNoBuffering | FileNative.FlagOpenReparsePoint | FileNative.FlagOpenNoRecall | FileNative.FlagSequentialScan,
            0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();

            // Certains pilotes refusent la lecture directe : la relecture se fait alors par le handle principal.
            return error is FileNative.ErrorInvalidParameter or FileNative.ErrorNotSupported
                ? null
                : throw MoveErrors.From(error, entry.FinalPath);
        }

        if (FileNative.GetFileInformationByHandle(handle, out var info) && info.VolumeSerial == entry.VolumeSerial
            && (((ulong)info.IndexHigh << 32) | info.IndexLow) == entry.FileId)
        {
            return handle;
        }

        handle.Dispose();
        throw new MoveIOException(MoveErrorKind.Other, entry.FinalPath, "Le fichier a été remplacé pendant sa relecture : " + entry.FinalPath);
    }
}
