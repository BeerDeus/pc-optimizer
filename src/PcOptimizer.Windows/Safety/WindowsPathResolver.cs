using System.Runtime.InteropServices;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Safety;

/// <summary>Résolution par GetFinalPathNameByHandle : liens, points de montage, SUBST et noms courts compris.</summary>
public sealed class WindowsPathResolver : IPathResolver
{
    public string? Resolve(string path)
    {
        if (!WindowsPath.TryNormalize(path, out var current))
        {
            return null;
        }

        var missing = new Stack<string>();
        while (true)
        {
            using (var handle = Open(current, followLinks: true))
            {
                if (!handle.IsInvalid)
                {
                    return FileNative.FinalPath(handle) is { } final ? Append(ExtendedPath.Remove(final), missing) : null;
                }

                if (Marshal.GetLastPInvokeError() is not (FileNative.ErrorFileNotFound or FileNative.ErrorPathNotFound))
                {
                    return null;
                }
            }

            using (var link = Open(current, followLinks: false))
            {
                if (!link.IsInvalid)
                {
                    // L'élément existe mais sa cible non : lien cassé, destination inconnue.
                    return null;
                }
            }

            if (WindowsPath.IsRoot(current))
            {
                return null;
            }

            var separator = current.LastIndexOf('\\');
            missing.Push(current[(separator + 1)..]);
            current = separator == 2 ? current[..3] : current[..separator];
        }
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle Open(string path, bool followLinks) =>
        FileNative.CreateFile(
            ExtendedPath.Add(path),
            0,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics | FileNative.FlagOpenNoRecall | (followLinks ? 0 : FileNative.FlagOpenReparsePoint),
            0);

    private static string Append(string existing, Stack<string> missing)
    {
        foreach (var segment in missing)
        {
            existing = existing.EndsWith('\\') ? existing + segment : existing + '\\' + segment;
        }

        return existing;
    }
}
