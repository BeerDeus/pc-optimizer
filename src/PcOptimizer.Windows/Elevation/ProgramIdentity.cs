using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

internal static class ProgramIdentity
{
    /// <summary>Vrai si ce processus est le même fichier .exe que nous, dans la même session Windows.</summary>
    public static bool IsSameProgram(int processId) =>
        ImagePath((uint)processId) is { } other
        && ImagePath((uint)Environment.ProcessId) is { } own
        && string.Equals(other, own, StringComparison.OrdinalIgnoreCase)
        && ElevationNative.ProcessIdToSessionId((uint)processId, out var otherSession)
        && ElevationNative.ProcessIdToSessionId((uint)Environment.ProcessId, out var ownSession)
        && otherSession == ownSession;

    private static unsafe string? ImagePath(uint processId)
    {
        using var process = ElevationNative.OpenProcess(ElevationNative.ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid)
        {
            return null;
        }

        var buffer = new char[32_768];
        var length = (uint)buffer.Length;
        fixed (char* path = buffer)
        {
            return ElevationNative.QueryFullProcessImageName(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
        }
    }
}
