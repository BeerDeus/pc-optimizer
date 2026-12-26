using System.ComponentModel;
using PcOptimizer.Core.Moving;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Moving;

/// <summary>Traduit les erreurs Windows en causes comprises par le moteur, avec un message affichable.</summary>
internal static class MoveErrors
{
    public static MoveIOException From(int error, string path)
    {
        var kind = error switch
        {
            FileNative.ErrorFileNotFound or FileNative.ErrorPathNotFound or MoveNative.ErrorNotReady => MoveErrorKind.NotFound,
            MoveNative.ErrorFileExists or MoveNative.ErrorAlreadyExists => MoveErrorKind.NameTaken,
            FileNative.ErrorSharingViolation or MoveNative.ErrorLockViolation or MoveNative.ErrorUserMappedFile => MoveErrorKind.InUse,
            FileNative.ErrorAccessDenied => MoveErrorKind.AccessDenied,
            MoveNative.ErrorDiskFull or MoveNative.ErrorHandleDiskFull => MoveErrorKind.DiskFull,
            FileNative.ErrorDirectoryNotEmpty => MoveErrorKind.NotEmpty,
            _ => MoveErrorKind.Other,
        };
        var message = kind switch
        {
            MoveErrorKind.NotFound => "Élément introuvable",
            MoveErrorKind.NameTaken => "Ce nom est déjà pris",
            MoveErrorKind.InUse => "Un programme utilise cet élément",
            MoveErrorKind.AccessDenied => "Windows a refusé l'accès, ou un programme utilise cet élément",
            MoveErrorKind.DiskFull => "Le disque est plein",
            MoveErrorKind.NotEmpty => "Le dossier n'est pas vide",
            _ => new Win32Exception(error).Message,
        };
        return new(kind, path, $"{message} : {path}", new Win32Exception(error));
    }

    /// <summary>Exécute une lecture ou une écriture .NET en traduisant ses exceptions.</summary>
    public static T Translate<T>(string path, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is not MoveIOException and (IOException or UnauthorizedAccessException))
        {
            throw From(e, path);
        }
    }

    /// <summary>
    /// L'antivirus et l'indexation ouvrent brièvement les fichiers qui viennent d'être écrits : un refus n'est retenu
    /// que s'il dure. Au plus une seconde d'attente.
    /// </summary>
    public static T RetryWhileBusy<T>(Func<T> action)
    {
        const int attempts = 6;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (MoveIOException e) when (attempt < attempts && e.Kind is (MoveErrorKind.InUse or MoveErrorKind.AccessDenied))
            {
                Thread.Sleep(200);
            }
        }
    }

    public static MoveIOException From(Exception e, string path) => e switch
    {
        MoveIOException known => known,
        FileNotFoundException or DirectoryNotFoundException => From(FileNative.ErrorFileNotFound, path),
        UnauthorizedAccessException => From(FileNative.ErrorAccessDenied, path),
        _ when (e.HResult & 0xFFFF_0000) == 0x8007_0000 => From(e.HResult & 0xFFFF, path),
        _ => new(MoveErrorKind.Other, path, e.Message, e),
    };
}
