using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;
using PcOptimizer.Windows.Scanning;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Accès disque du nettoyage : tout passe par <see cref="PinnedEntry"/>, jamais par une suppression par chemin.</summary>
public sealed class WindowsCleanupFileSystem : ICleanupFileSystem
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x0040_0000;

    /// <summary>
    /// Même liste que l'analyse de disque : par handle, sans suivre de lien, avec la nature de chaque lien donnée par Windows
    /// sans avoir à ouvrir l'élément.
    /// </summary>
    public CleanupFolder List(string directory)
    {
        var (finalPath, entries) = WindowsDirectoryEnumerator.ListPinned(directory);
        return new(finalPath,
        [
            .. entries.Select(e => new CleanupEntry
            {
                Name = e.Name,
                IsDirectory = e.IsDirectory,
                IsLink = e.IsLink,
                IsUnidentified = e.ReparseTag == 0,
                IsCloudOnly = e.IsCloudOnly,
                Size = e.LogicalSize,
                LastWrite = e.LastWrite,
                Created = e.Created,
            }),
        ]);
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
                IsUnidentified = entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.ReparseTag == 0,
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

        public DateTimeOffset? Changed => entry.ChangeTimeUtc;

        public uint LinkCount => entry.LinkCount;

        public (uint Volume, ulong File) Identity => (entry.VolumeSerial, entry.FileId);

        public void Delete() => entry.Delete();

        public void Dispose() => entry.Dispose();
    }
}
