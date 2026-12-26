using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Startup;

/// <summary>Lit la cible d'un raccourci telle qu'elle est écrite, sans la chercher ni afficher de fenêtre.</summary>
internal static unsafe class ShellLinkReader
{
    private const int MaxLength = 32_768;

    /// <summary>Cible <c>null</c> si le raccourci ne désigne pas un fichier (application du Store, élément du Panneau de configuration).</summary>
    public static (string? Target, string? Arguments) Read(string path)
    {
        var link = StartupNative.Create<StartupNative.IShellLink>(StartupNative.ShellLinkClass);
        try
        {
            ((StartupNative.IPersistFile)link).Load(path, StartupNative.StorageReadShared);
            var buffer = new char[MaxLength];
            fixed (char* pointer = buffer)
            {
                link.GetPath(pointer, buffer.Length, 0, StartupNative.GetRawPath);
                var target = StartupNative.Text(buffer);
                Array.Clear(buffer);
                link.GetArguments(pointer, buffer.Length);
                var arguments = StartupNative.Text(buffer);
                return (target.Length == 0 ? null : target, arguments.Length == 0 ? null : arguments);
            }
        }
        finally
        {
            StartupNative.Release(link);
        }
    }
}
