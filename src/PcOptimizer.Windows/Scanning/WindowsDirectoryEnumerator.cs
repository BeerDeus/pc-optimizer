using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Scanning;

internal enum ListingMethod
{
    IdBoth,
    Full,
    FindFirstFile,
}

/// <summary>
/// Liste un dossier par gros blocs, sans ouvrir les fichiers. Le dossier est ouvert sans suivre les liens puis
/// contrôlé par son handle : remplacé entre-temps par une junction, il est refusé.
/// </summary>
public sealed class WindowsDirectoryEnumerator : IDirectoryEnumerator
{
    private const int BufferBytes = 128 * 1024;

    public IReadOnlyList<RawEntry> List(string directory) => List(directory, ListingMethod.IdBoth);

    /// <summary>Essaie la méthode demandée, puis les plus simples si le système de fichiers ne la gère pas.</summary>
    internal static IReadOnlyList<RawEntry> List(string directory, ListingMethod method)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        using var placeholders = PlaceholderScope.Expose();
        using var handle = Open(directory);
        return List(handle, directory, method);
    }

    /// <summary>Liste un dossier et rend le chemin réel du handle qui a servi à le lister.</summary>
    internal static (string FinalPath, IReadOnlyList<RawEntry> Entries) ListPinned(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        using var placeholders = PlaceholderScope.Expose();
        using var handle = Open(directory);
        var final = FileNative.FinalPath(handle) ?? throw new IOException("Emplacement réel illisible : " + directory);

        // La liste par nom (repli) rouvrirait le dossier par son chemin : on lui donne celui qui vient d'être vérifié.
        var path = ExtendedPath.Remove(final);
        return (path, List(handle, path, ListingMethod.IdBoth));
    }

    private static List<RawEntry> List(SafeFileHandle handle, string directory, ListingMethod method)
    {
        var entries = new List<RawEntry>();
        if (method == ListingMethod.IdBoth
            && TryListByHandle(
                handle, directory, DirectoryInfoLayout.IdBoth,
                ScanningNative.FileIdBothDirectoryRestartInfo, ScanningNative.FileIdBothDirectoryInfo, entries))
        {
            return entries;
        }

        if (method != ListingMethod.FindFirstFile
            && TryListByHandle(
                handle, directory, DirectoryInfoLayout.Full,
                ScanningNative.FileFullDirectoryRestartInfo, ScanningNative.FileFullDirectoryInfo, entries))
        {
            return entries;
        }

        ListByName(directory, entries);
        return entries;
    }

    private static SafeFileHandle Open(string directory)
    {
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(directory),
            ScanningNative.FileListDirectory | FileNative.FileReadAttributes,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics | FileNative.FlagOpenReparsePoint | FileNative.FlagOpenNoRecall,
            0);
        try
        {
            if (handle.IsInvalid)
            {
                throw PinnedEntry.ToException(Marshal.GetLastPInvokeError(), directory);
            }

            if (ScanningNative.ReadAttributes(handle) is not { } info)
            {
                throw PinnedEntry.ToException(Marshal.GetLastPInvokeError(), directory);
            }

            if (EntryClassifier.IsLink(info.Attributes, info.ReparseTag))
            {
                throw new IOException("Ce dossier est un lien vers un autre emplacement : " + directory);
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Renvoie <c>false</c> si le système de fichiers ne gère pas cette forme de liste.</summary>
    private static unsafe bool TryListByHandle(
        SafeFileHandle handle, string directory, DirectoryInfoLayout layout, int firstClass, int nextClass, List<RawEntry> entries)
    {
        // Tableau de « long » : Windows exige un tampon aligné sur 8 octets.
        var buffer = ArrayPool<long>.Shared.Rent(BufferBytes / sizeof(long));
        try
        {
            fixed (long* pointer = buffer)
            {
                var isFirst = true;
                while (true)
                {
                    if (!FileNative.GetFileInformationByHandleEx(handle, isFirst ? firstClass : nextClass, pointer, BufferBytes))
                    {
                        var error = Marshal.GetLastPInvokeError();
                        if (error == ScanningNative.ErrorNoMoreFiles || (isFirst && error == FileNative.ErrorFileNotFound))
                        {
                            return true;
                        }

                        if (isFirst && error is ScanningNative.ErrorInvalidFunction or FileNative.ErrorNotSupported
                            or FileNative.ErrorInvalidParameter or ScanningNative.ErrorInvalidLevel)
                        {
                            return false;
                        }

                        throw PinnedEntry.ToException(error, directory);
                    }

                    DirectoryInfoParser.Parse(new ReadOnlySpan<byte>(pointer, BufferBytes), layout, entries);
                    isFirst = false;
                }
            }
        }
        finally
        {
            ArrayPool<long>.Shared.Return(buffer);
        }
    }

    /// <summary>Dernier recours : ni identifiant ni taille allouée dans la liste, la place occupée est demandée fichier par fichier.</summary>
    private static unsafe void ListByName(string directory, List<RawEntry> entries)
    {
        var prefix = ExtendedPath.Add(directory);
        prefix = prefix.EndsWith('\\') ? prefix : prefix + '\\';
        ScanningNative.FindData data;
        var search = ScanningNative.FindFirstFileEx(
            prefix + '*', ScanningNative.FindExInfoBasic, &data, ScanningNative.FindExSearchNameMatch, 0, ScanningNative.FindFirstExLargeFetch);
        if (search == ScanningNative.InvalidHandle)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is FileNative.ErrorFileNotFound or ScanningNative.ErrorNoMoreFiles)
            {
                return;
            }

            throw PinnedEntry.ToException(error, directory);
        }

        try
        {
            do
            {
                var name = new string(data.Name);
                if (name is "." or "..")
                {
                    continue;
                }

                var logicalSize = Combine(data.SizeHigh, data.SizeLow);
                entries.Add(DirectoryInfoParser.CreateEntry(
                    name,
                    data.Attributes,
                    data.ReparseTag,
                    logicalSize,
                    AllocatedSize(prefix + name, data, logicalSize),
                    Combine(data.CreationHigh, data.CreationLow),
                    Combine(data.WriteHigh, data.WriteLow),
                    fileId: 0));
            }
            while (ScanningNative.FindNextFile(search, &data));

            var end = Marshal.GetLastPInvokeError();
            if (end != ScanningNative.ErrorNoMoreFiles)
            {
                throw PinnedEntry.ToException(end, directory);
            }
        }
        finally
        {
            ScanningNative.FindClose(search);
        }
    }

    private static long AllocatedSize(string path, in ScanningNative.FindData data, long logicalSize)
    {
        var isDirectory = (data.Attributes & EntryClassifier.AttributeDirectory) != 0;
        if (isDirectory || EntryClassifier.Classify(data.Attributes, data.ReparseTag) is { IsLink: true } or { IsCloudOnly: true })
        {
            return 0;
        }

        var low = ScanningNative.GetCompressedFileSize(path, out var high);
        return low == ScanningNative.InvalidFileSize && Marshal.GetLastPInvokeError() != 0 ? logicalSize : Combine(high, low);
    }

    private static long Combine(uint high, uint low) => ((long)high << 32) | low;
}
