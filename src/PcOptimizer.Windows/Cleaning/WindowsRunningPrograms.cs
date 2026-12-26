using System.ComponentModel;
using System.Diagnostics;
using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Windows.Cleaning;

public sealed class WindowsRunningPrograms : IRunningPrograms
{
    /// <summary>Limité à cette session Windows : un navigateur ouvert par une autre session a son propre cache.</summary>
    public bool IsRunning(string processName)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var session = current.SessionId;
            var found = false;
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    found |= process.SessionId == session;
                }
            }

            return found;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return true;
        }
    }
}
