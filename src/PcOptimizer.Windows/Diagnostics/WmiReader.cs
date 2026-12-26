using System.Management;
using System.Runtime.InteropServices;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>
/// Lectures WMI. Appels bloquants : à lancer par <see cref="Core.Diagnostics.Collecting.BoundedRead"/>, qui borne leur durée.
/// </summary>
internal static class WmiReader
{
    public const string Cimv2 = @"root\CIMV2";
    public const string Storage = @"root\Microsoft\Windows\Storage";
    public const string Wmi = @"root\WMI";

    /// <exception cref="ManagementException">Classe absente, accès refusé ou service en panne.</exception>
    public static IReadOnlyList<PropertyRow> Query(string scope, string query, CancellationToken cancellationToken)
    {
        using var searcher = CreateSearcher(scope, query);
        using var results = searcher.Get();
        return Read(results, cancellationToken);
    }

    /// <summary>
    /// Compteurs de fiabilité par numéro de disque. Ils se lisent par association avec chaque disque ;
    /// un disque sans compteurs n'empêche pas de lire les autres.
    /// </summary>
    public static IReadOnlyDictionary<int, PropertyRow> ReliabilityCounters(CancellationToken cancellationToken)
    {
        const string CounterClass = "MSFT_StorageReliabilityCounter";
        var counters = new Dictionary<int, PropertyRow>();
        using var searcher = CreateSearcher(Storage, "SELECT * FROM MSFT_PhysicalDisk");
        using var disks = searcher.Get();
        foreach (var item in disks)
        {
            using (item)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is not ManagementObject disk || ToRow(disk).Number("DeviceId") is not (>= 0 and <= int.MaxValue and { } number))
                {
                    continue;
                }

                try
                {
                    using var related = disk.GetRelated(CounterClass);
                    if (Read(related, cancellationToken) is [var row, ..])
                    {
                        counters[(int)number] = row;
                    }
                }
                catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
                {
                    // Ce disque ne tient pas de compteurs : sa santé vient des autres sources.
                }
            }
        }

        return counters;
    }

    private static ManagementObjectSearcher CreateSearcher(string scope, string query) =>
        new(new ManagementScope(scope), new ObjectQuery(query), new System.Management.EnumerationOptions
        {
            Timeout = TimeSpan.FromSeconds(10),
            ReturnImmediately = true,
            Rewindable = false,
        });

    private static List<PropertyRow> Read(ManagementObjectCollection results, CancellationToken cancellationToken)
    {
        var rows = new List<PropertyRow>();
        foreach (var item in results)
        {
            using (item)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows.Add(ToRow(item));
            }
        }

        return rows;
    }

    private static PropertyRow ToRow(ManagementBaseObject item)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in item.Properties)
        {
            values[property.Name] = property.Value;
        }

        return new PropertyRow(values);
    }
}
