using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Scanning;

/// <summary>
/// Lecture de contenu sans jamais suivre un lien ni déclencher de téléchargement. Le contrôle porte sur le handle
/// qui sert ensuite à lire, et non sur le chemin.
/// </summary>
public sealed class WindowsSafeFileReader : ISafeFileReader, IFileStampReader
{
    public Stream OpenRead(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var handle = Open(path, FileNative.GenericRead, FileNative.FlagSequentialScan);
        try
        {
            // Tampon désactivé : l'appelant lit déjà par gros blocs.
            return new FileStream(handle, FileAccess.Read, bufferSize: 0, isAsync: false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public FileStamp? ReadStamp(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            using var handle = Open(path, FileNative.FileReadAttributes, 0);
            if (!FileNative.GetFileInformationByHandle(handle, out var info))
            {
                return null;
            }

            var lastWrite = ((long)info.WriteHigh << 32) | info.WriteLow;
            var id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
            return new FileStamp(
                ((long)info.SizeHigh << 32) | info.SizeLow,
                lastWrite <= 0 ? default : new DateTimeOffset(DateTime.FromFileTimeUtc(lastWrite)),
                id == ulong.MaxValue ? 0 : id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static SafeFileHandle Open(string path, uint access, uint extraFlags)
    {
        using var placeholders = PlaceholderScope.Expose();
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(path),
            access,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagOpenNoRecall | FileNative.FlagOpenReparsePoint | extraFlags,
            0);
        try
        {
            if (handle.IsInvalid)
            {
                throw PinnedEntry.ToException(Marshal.GetLastPInvokeError(), path);
            }

            if (ScanningNative.ReadAttributes(handle) is not { } info)
            {
                throw PinnedEntry.ToException(Marshal.GetLastPInvokeError(), path);
            }

            return EntryClassifier.IsContentReadable(info.Attributes, info.ReparseTag)
                ? handle
                : throw new IOException("Lien, fichier en ligne uniquement ou format spécial : lecture refusée. " + path);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
