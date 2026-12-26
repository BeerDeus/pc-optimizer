using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Restreint à System32 la recherche faite par Windows. Cela ne suffit pas dans un .exe unique : .NET essaie d'abord,
// par chemin complet, le dossier du .exe et son dossier d'extraction. Voir NativeLibraryHardening et docs/SECURITY.md.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: DisableRuntimeMarshalling]
