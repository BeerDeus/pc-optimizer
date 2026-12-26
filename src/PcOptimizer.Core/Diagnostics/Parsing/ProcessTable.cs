using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Compteurs d'un processus à un instant donné.</summary>
/// <param name="StartTicks">Date de création : distingue deux processus ayant reçu le même numéro.</param>
/// <param name="CpuTicks">Temps processeur total, en unités de 100 ns.</param>
/// <param name="MemoryBytes">Mémoire privée réellement en RAM, comme dans le Gestionnaire des tâches.</param>
/// <param name="IoBytes">Octets lus et écrits depuis le lancement.</param>
public sealed record ProcessSample(int Id, long StartTicks, string Name, long CpuTicks, long MemoryBytes, long IoBytes);

/// <summary>
/// Décode la table des processus de Windows 64 bits (SYSTEM_PROCESS_INFORMATION).
/// Une seule lecture couvre tous les processus, y compris ceux dont l'ouverture serait refusée sans droits.
/// </summary>
public static class ProcessTable
{
    private const int FixedSize = 256;
    private const int IdleProcessId = 0;

    /// <param name="buffer">Table brute.</param>
    /// <param name="baseAddress">Adresse du tampon lors de la lecture : les noms y sont désignés par pointeur.</param>
    public static IReadOnlyList<ProcessSample> Parse(ReadOnlySpan<byte> buffer, ulong baseAddress)
    {
        var samples = new List<ProcessSample>();
        var offset = 0L;
        while (offset + FixedSize <= buffer.Length)
        {
            var entry = buffer[(int)offset..];
            var id = (int)Int64(entry, 80);
            if (id != IdleProcessId)
            {
                samples.Add(new ProcessSample(
                    id,
                    Int64(entry, 32),
                    ReadName(buffer, entry, baseAddress) ?? "Processus " + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Int64(entry, 40) + Int64(entry, 48),
                    Int64(entry, 8),
                    unchecked(Int64(entry, 232) + Int64(entry, 240))));
            }

            var next = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            if (next == 0)
            {
                break;
            }

            offset += next;
        }

        return samples;
    }

    private static long Int64(ReadOnlySpan<byte> entry, int offset) => BinaryPrimitives.ReadInt64LittleEndian(entry[offset..]);

    private static string? ReadName(ReadOnlySpan<byte> buffer, ReadOnlySpan<byte> entry, ulong baseAddress)
    {
        var length = BinaryPrimitives.ReadUInt16LittleEndian(entry[56..]);
        var pointer = BinaryPrimitives.ReadUInt64LittleEndian(entry[64..]);
        if (length < 2 || pointer < baseAddress || pointer - baseAddress > (ulong)buffer.Length
            || (int)(pointer - baseAddress) + length > buffer.Length)
        {
            return null;
        }

        var name = new string(MemoryMarshal.Cast<byte, char>(buffer.Slice((int)(pointer - baseAddress), length)));
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[..^4] : name;
    }
}
