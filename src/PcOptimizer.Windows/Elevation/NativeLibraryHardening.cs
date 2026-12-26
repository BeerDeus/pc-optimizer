using System.Reflection;
using System.Runtime.InteropServices;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

/// <summary>
/// Force les DLL de Windows à venir de System32 dans le processus administrateur. Par défaut, .NET essaie d'abord un chemin
/// complet à côté du .exe puis dans son dossier d'extraction, ce qu'aucun réglage du chargeur de Windows n'empêche.
/// </summary>
/// <remarks>
/// Ne couvre ni ce que Windows et .NET ont chargé avant Main, ni les appels internes de System.Private.CoreLib, pour lesquels
/// .NET n'offre pas de point d'interception. Ces cas reposent sur <see cref="Core.Elevation.LaunchSafety"/>, vérifié par
/// l'application juste avant l'élévation.
/// </remarks>
internal static class NativeLibraryHardening
{
    /// <summary>Déjà en mémoire au moment où un composant les demande par leur seul nom.</summary>
    private static readonly string[] Preloaded =
    [
        "kernel32", "kernelbase", "ntdll", "advapi32", "sechost", "rpcrt4", "ole32", "oleaut32", "combase", "clbcatq",
        "shell32", "shlwapi", "user32", "version", "bcrypt", "bcryptprimitives", "crypt32", "secur32", "sspicli",
        "psapi", "userenv", "powrprof", "ws2_32",
    ];

    /// <returns>Faux si la protection n'a pas pu être posée : le processus doit alors s'arrêter.</returns>
    public static bool TryApply()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Protect(assembly);
        }

        AppDomain.CurrentDomain.AssemblyLoad += static (_, loaded) => Protect(loaded.LoadedAssembly);
        foreach (var name in Preloaded)
        {
            LoadFromSystem(name);
        }

        return ElevationNative.SetDefaultDllDirectories(ElevationNative.LibrarySearchSystem32);
    }

    /// <summary>Chemin complet dans System32, ou <c>null</c> si Windows n'a pas de DLL de ce nom.</summary>
    internal static string? FindSystemLibrary(string name)
    {
        if (name.Length == 0 || name.AsSpan().IndexOfAny('\\', '/', ':') >= 0)
        {
            return null;
        }

        var file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".drv", StringComparison.OrdinalIgnoreCase)
            ? name
            : name + ".dll";
        var path = Path.Combine(Environment.SystemDirectory, file);
        return File.Exists(path) ? path : null;
    }

    private static void Protect(Assembly assembly)
    {
        if (assembly.IsDynamic || assembly == typeof(object).Assembly)
        {
            return;
        }

        try
        {
            NativeLibrary.SetDllImportResolver(assembly, static (name, _, _) => LoadFromSystem(name));
        }
        catch (InvalidOperationException)
        {
            // Cette assembly a déjà son propre aiguillage : .NET n'en accepte qu'un.
        }
    }

    /// <returns>0 si la DLL n'est pas de Windows : .NET applique alors sa recherche habituelle.</returns>
    private static nint LoadFromSystem(string name) =>
        FindSystemLibrary(name) is { } path && NativeLibrary.TryLoad(path, out var handle) ? handle : 0;
}
