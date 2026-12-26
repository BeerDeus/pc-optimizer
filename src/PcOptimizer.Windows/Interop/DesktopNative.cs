using System.Runtime.InteropServices;

namespace PcOptimizer.Windows.Interop;

internal static partial class DesktopNative
{
    internal const uint DwmaUseImmersiveDarkMode = 20;

    /// <summary>Même attribut sur Windows 10 avant la version 2004.</summary>
    internal const uint DwmaUseImmersiveDarkModeBefore2004 = 19;

    /// <summary>ASFW_ANY : n'importe quel processus peut passer au premier plan.</summary>
    internal const uint AnyProcess = 0xFFFFFFFF;

    [LibraryImport("dwmapi.dll")]
    internal static unsafe partial int DwmSetWindowAttribute(nint window, uint attribute, int* value, uint size);

    [LibraryImport("user32.dll")]
    internal static partial int AllowSetForegroundWindow(uint processId);
}
