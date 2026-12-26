using System.IO.Enumeration;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Accès disque du nettoyage : tout passe par <see cref="PinnedEntry"/>, jamais par une suppression par chemin.</summary>
public sealed class WindowsCleanupFileSystem : ICleanupFileSystem
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x0004_0000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x0040_0000;

    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    public IReadOnlyList<CleanupEntry> List(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var found = new FileSystemEnumerable<(CleanupEntry Entry, FileAttributes Attributes)>(
            ExtendedPath.Add(directory),
            static (ref FileSystemEntry entry) => (
                new CleanupEntry
                {
                    Name = entry.FileName.ToString(),
                    IsDirectory = entry.IsDirectory,
                    IsCloudOnly = (entry.Attributes & (RecallOnOpen | RecallOnDataAccess | FileAttributes.Offline)) != 0,
                    Size = entry.IsDirectory ? 0 : entry.Length,
                    LastWrite = entry.LastWriteTimeUtc,
                    Created = entry.CreationTimeUtc,
                },
                entry.Attributes),
            Everything);
        return
        [
            .. found.Select(f => f.Attributes.HasFlag(FileAttributes.ReparsePoint) && !f.Entry.IsCloudOnly
                ? f.Entry with { IsLink = IsLink(Path.Join(directory, f.Entry.Name)) }
                : f.Entry),
        ];
    }

    public CleanupEntry? Find(string path)
    {
        try
        {
            using var entry = PinnedEntry.Open(path, PinOptions.None);
            return new CleanupEntry
            {
                Name = Path.GetFileName(path),
                IsDirectory = entry.IsDirectory,
                IsLink = entry.IsLink,
                IsCloudOnly = IsCloudOnly(entry),
                Size = entry.IsDirectory ? 0 : entry.Size,
                LastWrite = entry.LastWriteUtc,
                Created = entry.CreationUtc,
            };
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public ICleanupHandle Open(string path, CleanupAccess access) => new Handle(PinnedEntry.Open(path, access switch
    {
        CleanupAccess.DeleteFile => PinOptions.ForDeletion | PinOptions.Exclusive,
        CleanupAccess.DeleteFolderOrLink => PinOptions.ForDeletion,
        _ => PinOptions.None,
    }));

    // RecallOnOpen n'a ce sens que dans une liste : sur un handle, le même bit signale des attributs étendus.
    private static bool IsCloudOnly(PinnedEntry entry) =>
        (entry.Attributes & (RecallOnDataAccess | FileAttributes.Offline)) != 0;

    private static bool IsLink(string path)
    {
        try
        {
            using var entry = PinnedEntry.Open(path, PinOptions.None);
            return entry.IsLink;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nature inconnue : traité comme un lien, donc jamais parcouru.
            return true;
        }
    }

    private sealed class Handle(PinnedEntry entry) : ICleanupHandle
    {
        public string FinalPath => entry.FinalPath;

        public bool IsDirectory => entry.IsDirectory;

        public bool IsLink => entry.IsLink;

        public bool IsCloudOnly => IsCloudOnly(entry);

        public long SizeOnDisk
        {
            get
            {
                if ((entry.Attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) == 0)
                {
                    return entry.Size;
                }

                var low = CleaningNative.GetCompressedFileSize(ExtendedPath.Add(entry.FinalPath), out var high);
                return low == CleaningNative.InvalidFileSize && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != 0
                    ? entry.Size
                    : ((long)high << 32) | low;
            }
        }

        public DateTimeOffset LastWrite => entry.LastWriteUtc;

        public DateTimeOffset Created => entry.CreationUtc;

        public uint LinkCount => entry.LinkCount;

        public (uint Volume, ulong File) Identity => (entry.VolumeSerial, entry.FileId);

        public void Delete() => entry.Delete();

        public void Dispose() => entry.Dispose();
    }
}
