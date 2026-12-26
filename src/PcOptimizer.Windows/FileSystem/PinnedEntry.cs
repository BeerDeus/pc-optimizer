using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.FileSystem;

[Flags]
public enum PinOptions
{
    None = 0,

    /// <summary>Permet de lire le contenu par le même handle (pour revérifier l'empreinte avant de supprimer).</summary>
    ReadContent = 1,

    /// <summary>Refuse l'ouverture si un autre programme utilise le fichier, et l'empêche de l'ouvrir ensuite.</summary>
    Exclusive = 2,

    /// <summary>Demande le droit de suppression.</summary>
    ForDeletion = 4,

    /// <summary>Laisse les autres programmes lire, mais ni modifier ni supprimer pendant ce temps.</summary>
    DenyWrites = 8,
}

/// <summary>
/// Fichier, dossier ou lien « épinglé » par un handle, sans jamais suivre un lien ni déclencher de téléchargement.
/// Contrôle et suppression portent sur le même objet : remplacer un dossier par une junction entre les deux
/// n'a aucun effet. C'est la seule façon autorisée de supprimer dans cette application.
/// </summary>
public sealed class PinnedEntry : IDisposable
{
    private const uint NameSurrogateBit = 0x2000_0000;

    private readonly SafeFileHandle _handle;

    private PinnedEntry(
        SafeFileHandle handle, string finalPath, FileNative.ByHandleFileInformation info, uint reparseTag, DateTime? changeTime)
    {
        _handle = handle;
        FinalPath = finalPath;
        Attributes = (FileAttributes)info.Attributes;
        Size = ((long)info.SizeHigh << 32) | info.SizeLow;
        LastWriteUtc = ToDate(info.WriteHigh, info.WriteLow);
        CreationUtc = ToDate(info.CreationHigh, info.CreationLow);
        LinkCount = info.LinkCount;
        VolumeSerial = info.VolumeSerial;
        FileId = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        ReparseTag = reparseTag;
        ChangeTimeUtc = changeTime;
    }

    /// <summary>Chemin réel, sans préfixe « \\?\ ». Pour un lien, le chemin du lien lui-même.</summary>
    public string FinalPath { get; }

    public FileAttributes Attributes { get; }

    public long Size { get; }

    public DateTime LastWriteUtc { get; }

    public DateTime CreationUtc { get; }

    /// <summary>
    /// Dernier changement noté par NTFS lui-même : contenu, attributs, dates, nom ou emplacement. Restaurer d'anciennes
    /// dates ne la recule pas. <c>null</c> si le système de fichiers ne la tient pas.
    /// </summary>
    public DateTime? ChangeTimeUtc { get; }

    public uint LinkCount { get; }

    public uint VolumeSerial { get; }

    public ulong FileId { get; }

    public uint ReparseTag { get; }

    public bool IsDirectory => Attributes.HasFlag(FileAttributes.Directory);

    /// <summary>Junction, lien symbolique ou point de montage.</summary>
    public bool IsLink => Attributes.HasFlag(FileAttributes.ReparsePoint) && (ReparseTag & NameSurrogateBit) != 0;

    /// <summary>Pour les lectures d'informations supplémentaires sur ce même objet.</summary>
    internal SafeFileHandle Handle => _handle;

    /// <exception cref="FileNotFoundException">L'élément n'existe pas.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    /// <exception cref="IOException">Fichier utilisé par un autre programme ou illisible.</exception>
    public static unsafe PinnedEntry Open(string path, PinOptions options)
    {
        var access = FileNative.FileReadAttributes;
        if (options.HasFlag(PinOptions.ReadContent))
        {
            access |= FileNative.GenericRead;
        }

        if (options.HasFlag(PinOptions.ForDeletion))
        {
            access |= FileNative.Delete;
        }

        // Sans cela, Windows peut présenter un fichier OneDrive « en ligne uniquement » comme un fichier ordinaire.
        using var placeholders = PlaceholderScope.Expose();
        var handle = FileNative.CreateFile(
            ExtendedPath.Add(path),
            access,
            options.HasFlag(PinOptions.Exclusive) ? FileNative.ShareNone
                : options.HasFlag(PinOptions.DenyWrites) ? FileNative.ShareRead
                : FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics | FileNative.FlagOpenReparsePoint | FileNative.FlagOpenNoRecall,
            0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw ToException(error, path);
        }

        try
        {
            if (!FileNative.GetFileInformationByHandle(handle, out var info))
            {
                throw ToException(Marshal.GetLastPInvokeError(), path);
            }

            uint tag = 0;
            if (((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint))
            {
                FileNative.AttributeTagInformation tagInfo;
                if (!FileNative.GetFileInformationByHandleEx(
                    handle, FileNative.FileAttributeTagInfo, &tagInfo, (uint)sizeof(FileNative.AttributeTagInformation)))
                {
                    throw ToException(Marshal.GetLastPInvokeError(), path);
                }

                tag = tagInfo.ReparseTag;
            }

            var final = FileNative.FinalPath(handle)
                ?? throw new IOException("Emplacement réel illisible : " + path);
            return new PinnedEntry(handle, ExtendedPath.Remove(final), info, tag, ReadChangeTime(handle));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Lit le contenu par ce handle. Nécessite <see cref="PinOptions.ReadContent"/>.</summary>
    public int Read(Span<byte> buffer, long offset) => RandomAccess.Read(_handle, buffer, offset);

    /// <summary>
    /// Supprime l'objet épinglé et lui seul : un dossier non vide est refusé, un lien est supprimé sans toucher sa cible.
    /// L'appelant doit avoir contrôlé <see cref="FinalPath"/> avec la liste noire.
    /// </summary>
    public unsafe void Delete()
    {
        var flags = FileNative.DispositionDelete | FileNative.DispositionPosixSemantics | FileNative.DispositionIgnoreReadOnly;
        if (FileNative.SetFileInformationByHandle(_handle, FileNative.FileDispositionInfoEx, &flags, sizeof(uint)))
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error is FileNative.ErrorInvalidParameter or FileNative.ErrorNotSupported)
        {
            // Système de fichiers sans sémantique POSIX.
            byte delete = 1;
            if (FileNative.SetFileInformationByHandle(_handle, FileNative.FileDispositionInfo, &delete, sizeof(byte)))
            {
                return;
            }

            error = Marshal.GetLastPInvokeError();
        }

        throw ToException(error, FinalPath);
    }

    public void Dispose() => _handle.Dispose();

    internal static Exception ToException(int error, string path)
    {
        var message = new Win32Exception(error).Message;
        return error switch
        {
            FileNative.ErrorFileNotFound or FileNative.ErrorPathNotFound => new FileNotFoundException(message, path),
            FileNative.ErrorAccessDenied => new UnauthorizedAccessException($"{message} : {path}"),
            _ => new IOException($"{message} : {path}", unchecked((int)0x8007_0000) | error),
        };
    }

    private static unsafe DateTime? ReadChangeTime(SafeFileHandle handle)
    {
        MoveNative.BasicInformation info;
        return FileNative.GetFileInformationByHandleEx(
            handle, MoveNative.FileBasicInfo, &info, (uint)sizeof(MoveNative.BasicInformation))
            && info.Change > 0 && info.Change <= DateTime.MaxValue.ToFileTimeUtc()
            ? DateTime.FromFileTimeUtc(info.Change)
            : null;
    }

    /// <summary>Date NTFS ; une valeur absurde, possible sur un fichier abîmé, ne doit pas faire échouer la lecture.</summary>
    internal static DateTime ToDate(uint high, uint low)
    {
        var ticks = ((long)high << 32) | low;
        return ticks <= 0 || ticks > DateTime.MaxValue.ToFileTimeUtc() ? DateTime.UnixEpoch : DateTime.FromFileTimeUtc(ticks);
    }
}
