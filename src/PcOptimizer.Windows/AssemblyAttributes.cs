using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Les DLL système sont chargées uniquement depuis System32 : une DLL piégée posée à côté du .exe est ignorée.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: DisableRuntimeMarshalling]
