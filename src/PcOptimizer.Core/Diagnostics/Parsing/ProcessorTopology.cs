using System.Buffers.Binary;

namespace PcOptimizer.Core.Diagnostics.Parsing;

public static class ProcessorTopology
{
    /// <summary>Nombre de cœurs physiques dans une réponse de GetLogicalProcessorInformationEx, ou <c>null</c>.</summary>
    public static int? CountCores(ReadOnlySpan<byte> buffer)
    {
        const uint RelationProcessorCore = 0;
        var cores = 0;
        while (buffer.Length >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
            if (size < 8 || size > buffer.Length)
            {
                break;
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) == RelationProcessorCore)
            {
                cores++;
            }

            buffer = buffer[(int)size..];
        }

        return cores == 0 ? null : cores;
    }
}
