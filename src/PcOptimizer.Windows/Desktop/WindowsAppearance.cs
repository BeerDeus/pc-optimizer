using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Desktop;

public sealed class WindowsAppearance : ISystemAppearance
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public bool? AppsUseLightTheme
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                return key?.GetValue("AppsUseLightTheme") is int value ? value != 0 : null;
            }
            catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException)
            {
                // Préférence illisible : l'interface garde le thème clair.
                return null;
            }
        }
    }

    public unsafe void SetTitleBarTheme(nint window, bool dark)
    {
        if (window == 0)
        {
            return;
        }

        // Décoration seulement : un refus de Windows laisse la barre de titre standard.
        var value = dark ? 1 : 0;
        if (DesktopNative.DwmSetWindowAttribute(window, DesktopNative.DwmaUseImmersiveDarkMode, &value, sizeof(int)) != 0)
        {
            _ = DesktopNative.DwmSetWindowAttribute(window, DesktopNative.DwmaUseImmersiveDarkModeBefore2004, &value, sizeof(int));
        }
    }
}
