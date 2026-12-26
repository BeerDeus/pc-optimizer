using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Lecture seule de l'état de Windows Update.</summary>
public sealed class WindowsUpdateActivity : IUpdateActivityReader
{
    internal static readonly Guid UpdateInstaller = new("D2E0FE7F-D23E-48E1-93C0-6FA8CC346474");
    internal static readonly Guid UpdateSystemInfo = new("C01B9BA0-BEA7-41BA-B604-D0A36F469133");

    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";

    private static readonly string[] RebootKeys =
    [
        CurrentVersion + @"WindowsUpdate\Auto Update\RebootRequired",
        CurrentVersion + @"Component Based Servicing\RebootPending",
        CurrentVersion + @"Component Based Servicing\RebootInProgress",
    ];

    /// <summary>
    /// Installateurs de mises à jour. TiWorker n'y figure pas : il reste actif plusieurs minutes après une simple mesure.
    /// </summary>
    private static readonly string[] Installers = ["wusa", "SetupHost", "WindowsUpdateBox"];

    public UpdateActivity Read() => new UpdateSignals(
        AutomationNative.ReadBoolean(UpdateInstaller, "IsBusy"),
        ReadInstallers(),
        AutomationNative.ReadBoolean(UpdateSystemInfo, "RebootRequired"),
        ReadRebootKeys()).Evaluate();

    public UpdateActivity ReadWithoutService() => new UpdateSignals(false, ReadInstallers(), false, ReadRebootKeys()).Evaluate();

    private static bool? ReadInstallers()
    {
        try
        {
            return Installers.Any(IsRunning);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static bool? ReadRebootKeys()
    {
        try
        {
            return RebootKeys.Any(Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static bool Exists(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(name);
        return key is not null;
    }

    private static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }
}
