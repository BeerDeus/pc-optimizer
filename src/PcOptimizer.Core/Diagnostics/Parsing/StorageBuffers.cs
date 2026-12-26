using System.Buffers.Binary;
using System.Text;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Identité d'un disque (STORAGE_DEVICE_DESCRIPTOR). Le numéro de série n'est volontairement pas lu.</summary>
public sealed record StorageDeviceDescriptor(string? Model, BusKind Bus, bool RemovableMedia);

/// <summary>
/// Décodage des tampons renvoyés par DeviceIoControl. Tout est borné : un tampon tronqué donne <c>null</c>, jamais une exception.
/// </summary>
public static class StorageBuffers
{
    private const int ProtocolDataHeader = 8;
    private const int ProtocolSpecificDataSize = 40;
    private const short TemperatureNotReported = short.MinValue;

    // Marques placées par les pilotes dans le champ « fabricant » : elles n'apprennent rien.
    private static readonly string[] GenericVendors = ["NVMe", "ATA", "USB", "Generic"];

    private static readonly string[] VirtualModels =
        ["Virtual Disk", "VMware", "VBOX", "QEMU", "Virtual HD", "VirtIO", "Xen", "Google PersistentDisk", "Amazon Elastic Block"];

    public static StorageDeviceDescriptor? DeviceDescriptor(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 32)
        {
            return null;
        }

        var vendor = AsciiAt(buffer, UInt32(buffer, 12));
        var product = AsciiAt(buffer, UInt32(buffer, 16));
        if (vendor is not null && GenericVendors.Contains(vendor, StringComparer.OrdinalIgnoreCase) && product is not null)
        {
            vendor = null;
        }

        var model = (vendor, product) switch
        {
            (null, _) => product,
            (_, null) => vendor,
            _ => $"{vendor} {product}",
        };
        return new StorageDeviceDescriptor(model, Bus(UInt32(buffer, 28), model), buffer[10] != 0);
    }

    /// <summary>Traduit STORAGE_BUS_TYPE, en tenant compte des machines virtuelles qui se présentent comme SCSI ou SATA.</summary>
    public static BusKind Bus(uint? value, string? model)
    {
        if (model is not null && VirtualModels.Any(v => model.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            return BusKind.Virtual;
        }

        return value switch
        {
            null or 0 => BusKind.Unknown,
            3 or 11 => BusKind.Sata,
            7 => BusKind.Usb,
            8 => BusKind.Raid,
            12 => BusKind.Sd,
            14 or 15 or 16 => BusKind.Virtual, // virtuel, fichier VHD monté, espace de stockage
            17 => BusKind.Nvme,
            _ => BusKind.Other,
        };
    }

    /// <summary>Booléen des descripteurs SeekPenalty et Trim (octet 8).</summary>
    public static bool? FlagDescriptor(ReadOnlySpan<byte> buffer) => buffer.Length > 8 ? buffer[8] != 0 : null;

    /// <summary>Taille du disque (DISK_GEOMETRY_EX).</summary>
    public static long? DiskSize(ReadOnlySpan<byte> buffer) =>
        buffer.Length >= 32 ? Plausible.Positive(BinaryPrimitives.ReadInt64LittleEndian(buffer[24..])) : null;

    /// <summary>Numéros des disques portant un volume (VOLUME_DISK_EXTENTS), sans doublon, dans l'ordre du volume.</summary>
    public static IReadOnlyList<int> DiskExtents(ReadOnlySpan<byte> buffer)
    {
        const int First = 8;
        const int Size = 24;
        var numbers = new List<int>();
        if (UInt32(buffer, 0) is not { } count)
        {
            return numbers;
        }

        for (var i = 0; i < count && First + ((i + 1) * Size) <= buffer.Length; i++)
        {
            var number = BinaryPrimitives.ReadInt32LittleEndian(buffer[(First + (i * Size))..]);
            if (number >= 0 && !numbers.Contains(number))
            {
                numbers.Add(number);
            }
        }

        return numbers;
    }

    /// <summary>
    /// Température la plus haute du disque (STORAGE_TEMPERATURE_DATA_DESCRIPTOR), en °C.
    /// </summary>
    public static int? Temperature(ReadOnlySpan<byte> buffer)
    {
        const int First = 24;
        const int Size = 16;
        if (buffer.Length < First)
        {
            return null;
        }

        int? highest = null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(buffer[12..]);
        for (var i = 0; i < count && First + ((i + 1) * Size) <= buffer.Length; i++)
        {
            var value = BinaryPrimitives.ReadInt16LittleEndian(buffer[(First + (i * Size) + 2)..]);
            if (value != TemperatureNotReported && Plausible.DiskTemperature(value) is { } celsius && celsius > (highest ?? 0))
            {
                highest = celsius;
            }
        }

        return highest;
    }

    /// <summary>Requête STORAGE_PROPERTY_QUERY demandant le journal de santé NVMe, avec la place pour la réponse.</summary>
    public static byte[] NvmeHealthQuery(uint propertyId)
    {
        const uint ProtocolNvme = 3;
        const uint DataTypeLogPage = 2;
        var buffer = new byte[ProtocolDataHeader + ProtocolSpecificDataSize + NvmeSmartLog.PageSize];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, propertyId);
        var specific = span[ProtocolDataHeader..];
        BinaryPrimitives.WriteUInt32LittleEndian(specific, ProtocolNvme);
        BinaryPrimitives.WriteUInt32LittleEndian(specific[4..], DataTypeLogPage);
        BinaryPrimitives.WriteUInt32LittleEndian(specific[8..], NvmeSmartLog.LogPageId);
        BinaryPrimitives.WriteUInt32LittleEndian(specific[16..], ProtocolSpecificDataSize);
        BinaryPrimitives.WriteUInt32LittleEndian(specific[20..], NvmeSmartLog.PageSize);
        return buffer;
    }

    /// <summary>Journal NVMe contenu dans une réponse STORAGE_PROTOCOL_DATA_DESCRIPTOR.</summary>
    public static NvmeSmartLog? NvmeHealthResponse(ReadOnlySpan<byte> buffer)
    {
        if (UInt32(buffer, ProtocolDataHeader + 16) is not { } offset
            || UInt32(buffer, ProtocolDataHeader + 20) is not { } length
            || offset < ProtocolSpecificDataSize
            || length < NvmeSmartLog.PageSize
            || ProtocolDataHeader + (long)offset + NvmeSmartLog.PageSize > buffer.Length)
        {
            return null;
        }

        return NvmeSmartLog.Parse(buffer.Slice(ProtocolDataHeader + (int)offset, NvmeSmartLog.PageSize));
    }

    /// <summary>Numéros N des noms « PhysicalDriveN » dans la liste de périphériques de Windows (chaînes séparées par des zéros).</summary>
    public static IReadOnlyList<int> PhysicalDriveNumbers(ReadOnlySpan<char> names)
    {
        const string Prefix = "PhysicalDrive";
        var numbers = new SortedSet<int>();
        foreach (var range in names.Split('\0'))
        {
            var name = names[range];
            if (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name[Prefix.Length..], System.Globalization.NumberStyles.None, null, out var number))
            {
                numbers.Add(number);
            }
        }

        return [.. numbers];
    }

    private static uint? UInt32(ReadOnlySpan<byte> buffer, int offset) =>
        buffer.Length >= offset + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(buffer[offset..]) : null;

    private static string? AsciiAt(ReadOnlySpan<byte> buffer, uint? offset)
    {
        if (offset is not { } start || start == 0 || start >= buffer.Length)
        {
            return null;
        }

        var text = buffer[(int)start..];
        var end = text.IndexOf((byte)0);
        var value = Encoding.ASCII.GetString(end < 0 ? text : text[..end]);
        value = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return value.Length == 0 ? null : value;
    }
}
