using System.Buffers.Binary;
using System.Text;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

/// <summary>Construit à la main les tampons que Windows renverrait.</summary>
internal static class CollectBuffers
{
    public static byte[] NvmePage(
        byte warning = 0, int celsius = 40, byte spare = 100, byte threshold = 10, byte wear = 3, ulong hours = 1200, ulong mediaErrors = 0)
    {
        var page = new byte[512];
        page[0] = warning;
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(1), (ushort)(celsius + 273));
        page[3] = spare;
        page[4] = threshold;
        page[5] = wear;
        BinaryPrimitives.WriteUInt64LittleEndian(page.AsSpan(128), hours);
        BinaryPrimitives.WriteUInt64LittleEndian(page.AsSpan(160), mediaErrors);
        return page;
    }

    public static NvmeSmartLog Nvme(byte warning = 0, byte wear = 3, ulong mediaErrors = 0) =>
        NvmeSmartLog.Parse(NvmePage(warning, wear: wear, mediaErrors: mediaErrors))!;

    public static byte[] AtaSector(params (byte Id, byte Current, ulong Raw)[] attributes)
    {
        var sector = new byte[512];
        sector[0] = 0x10;
        for (var i = 0; i < attributes.Length; i++)
        {
            var entry = sector.AsSpan(2 + (i * 12), 12);
            entry[0] = attributes[i].Id;
            entry[3] = attributes[i].Current;
            entry[4] = attributes[i].Current;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[5..], (uint)attributes[i].Raw);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[9..], (ushort)(attributes[i].Raw >> 32));
        }

        return sector;
    }

    public static AtaSmartData Ata(params (byte Id, byte Current, ulong Raw)[] attributes) =>
        AtaSmartData.Parse(AtaSector(attributes))!;

    public static byte[] DeviceDescriptor(string? vendor, string? product, uint bus, bool removable = false)
    {
        var buffer = new byte[256];
        buffer[10] = removable ? (byte)1 : (byte)0;
        Write(vendor, 12, 64);
        Write(product, 16, 128);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(28), bus);
        return buffer;

        void Write(string? text, int offsetField, int position)
        {
            if (text is not null)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offsetField), (uint)position);
                Encoding.ASCII.GetBytes(text).CopyTo(buffer, position);
            }
        }
    }

    public static PropertyRow Row(params (string Name, object? Value)[] values) =>
        new(values.ToDictionary(v => v.Name, v => v.Value));
}
