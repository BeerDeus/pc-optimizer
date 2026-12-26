using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>Mesure les programmes en cours entre deux relevés de la table des processus.</summary>
internal static class ProcessReader
{
    private static readonly TimeSpan NamesTimeout = TimeSpan.FromSeconds(4);

    public static async Task<IReadOnlyList<ProcessUsage>> MeasureAsync(TimeSpan window, CancellationToken cancellationToken)
    {
        var start = ReadTable();
        var started = Stopwatch.GetTimestamp();
        await Task.Delay(window, cancellationToken).ConfigureAwait(false);
        var end = ReadTable();
        var elapsed = Stopwatch.GetElapsedTime(started);
        var usages = ActivityCalculator.Processes(start, end, elapsed, SystemReader.LogicalProcessorCount());

        // Rempli au fur et à mesure : si un programme est sur un lecteur réseau muet, les noms déjà lus sont gardés.
        var names = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var idsByName = end.ToLookup(p => p.Name, p => p.Id, StringComparer.OrdinalIgnoreCase);
        await BoundedRead.TryRunAsync(
            token =>
            {
                foreach (var usage in usages)
                {
                    token.ThrowIfCancellationRequested();
                    // Une instance peut être protégée ou déjà fermée ; inutile de toutes les essayer.
                    if (idsByName[usage.Name].Take(3).Select(ReadDisplayName).FirstOrDefault(n => n is not null) is { } name)
                    {
                        names[usage.Name] = name;
                    }
                }

                return true;
            },
            false,
            NamesTimeout,
            cancellationToken).ConfigureAwait(false);
        return [.. usages.Select(u => u with { DisplayName = names.GetValueOrDefault(u.Name) })];
    }

    /// <exception cref="Win32Exception">Table illisible.</exception>
    internal static unsafe IReadOnlyList<ProcessSample> ReadTable()
    {
        var size = 1_048_576;
        while (true)
        {
            var buffer = new byte[size];
            fixed (byte* pointer = buffer)
            {
                var status = DiagnosticsNative.NtQuerySystemInformation(
                    DiagnosticsNative.SystemProcessInformation, pointer, (uint)size, out var returned);
                if (status == 0)
                {
                    return ProcessTable.Parse(buffer.AsSpan(0, (int)Math.Min(returned, (uint)size)), (ulong)pointer);
                }

                if (status != DiagnosticsNative.StatusInfoLengthMismatch || size >= 134_217_728)
                {
                    throw new Win32Exception($"Table des processus illisible (0x{status:X8}).");
                }
            }

            // Des processus peuvent apparaître entre deux essais : on double plutôt que de viser juste.
            size *= 2;
        }
    }

    private static string? ReadDisplayName(int processId)
    {
        if (DiagnosticsNative.ProcessPath(processId) is not { } path)
        {
            return null;
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var name = string.IsNullOrWhiteSpace(info.FileDescription) ? info.ProductName : info.FileDescription;
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Programme supprimé ou protégé : son nom de fichier suffira.
            return null;
        }
    }
}
