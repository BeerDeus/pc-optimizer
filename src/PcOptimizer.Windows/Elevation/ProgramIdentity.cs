using Microsoft.Win32.SafeHandles;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

internal static class ProgramIdentity
{
    /// <summary>
    /// Handle de ce processus s'il exécute le même fichier .exe que nous, dans la même session Windows ; sinon <c>null</c>.
    /// Tous les contrôles portent sur ce handle, à garder ouvert aussi longtemps que l'on se fie au processus.
    /// </summary>
    public static SafeProcessHandle? OpenIfSameProgram(int processId)
    {
        var process = Open(processId);
        if (process is not null)
        {
            using var own = Open(Environment.ProcessId);
            if (own is not null
                && ImagePath(process) is { } path
                && string.Equals(path, ImagePath(own), StringComparison.OrdinalIgnoreCase)
                && Session(processId) is { } session
                && session == Session(Environment.ProcessId))
            {
                return process;
            }

            process.Dispose();
        }

        return null;
    }

    private static SafeProcessHandle? Open(int processId)
    {
        var process = ElevationNative.OpenProcess(ElevationNative.ProcessQueryLimitedInformation, false, (uint)processId);
        if (!process.IsInvalid)
        {
            return process;
        }

        process.Dispose();
        return null;
    }

    private static uint? Session(int processId) =>
        ElevationNative.ProcessIdToSessionId((uint)processId, out var session) ? session : null;

    private static unsafe string? ImagePath(SafeProcessHandle process)
    {
        var buffer = new char[32_768];
        var length = (uint)buffer.Length;
        fixed (char* path = buffer)
        {
            return ElevationNative.QueryFullProcessImageName(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
        }
    }
}
