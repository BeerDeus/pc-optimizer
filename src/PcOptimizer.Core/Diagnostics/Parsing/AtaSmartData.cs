using System.Buffers.Binary;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <param name="Current">Valeur normalisée : elle baisse quand l'état se dégrade.</param>
/// <param name="Raw">Six octets propres au constructeur.</param>
public sealed record AtaSmartAttribute(byte Id, byte Current, byte Worst, ulong Raw);

/// <summary>Attributs SMART d'un disque SATA (secteur « SMART READ DATA »).</summary>
public sealed class AtaSmartData
{
    private const int HeaderSize = 2;
    private const int EntrySize = 12;
    private const int EntryCount = 30;
    private const int MinimumSize = HeaderSize + (EntrySize * EntryCount);

    private const byte Reallocated = 5;
    private const byte PowerOn = 9;
    private const byte ReportedUncorrectable = 187;
    private const byte AirflowTemperature = 190;
    private const byte Temperature = 194;
    private const byte Pending = 197;
    private const byte OfflineUncorrectable = 198;

    // Attributs dont la valeur normalisée est la durée de vie restante en %, du plus fiable au moins fiable :
    // 231 « SSD life left », 202 « percent lifetime remaining » (Micron), 177 « wear leveling » (Samsung),
    // 233 « media wearout indicator » (Intel ; d'autres marques y comptent des écritures).
    private static readonly byte[] LifeLeft = [231, 202, 177, 233];

    private readonly Dictionary<byte, AtaSmartAttribute> _attributes;

    private AtaSmartData(Dictionary<byte, AtaSmartAttribute> attributes) => _attributes = attributes;

    public IReadOnlyCollection<AtaSmartAttribute> Attributes => _attributes.Values;

    // Mot bas seulement : plusieurs marques rangent un second compteur dans les octets suivants.
    public long? ReallocatedSectors => Raw(Reallocated, 16);

    public long? PendingSectors => Raw(Pending, 32);

    public long? UncorrectableErrors =>
        (Raw(ReportedUncorrectable, 32), Raw(OfflineUncorrectable, 32)) switch
        {
            ({ } reported, { } offline) => Math.Max(reported, offline),
            var (reported, offline) => reported ?? offline,
        };

    // Les octets hauts contiennent parfois des minutes ou des millisecondes.
    public long? PowerOnHours => Raw(PowerOn, 24);

    // Les octets hauts contiennent souvent le minimum et le maximum.
    public int? TemperatureCelsius =>
        Plausible.DiskTemperature(Raw(Temperature, 8)) ?? Plausible.DiskTemperature(Raw(AirflowTemperature, 8));

    /// <summary>Vrai si au moins un compteur de secteurs défectueux est lisible.</summary>
    public bool HasReliabilityCounters =>
        ReallocatedSectors is not null || PendingSectors is not null || UncorrectableErrors is not null;

    /// <summary>
    /// Usure en %. À n'utiliser que pour un SSD : sur un disque dur, ces numéros désignent autre chose.
    /// Une valeur normalisée hors de 1 à 100 est ambiguë et ignorée.
    /// </summary>
    public int? SsdWearPercent
    {
        get
        {
            foreach (var id in LifeLeft)
            {
                if (_attributes.TryGetValue(id, out var attribute) && attribute.Current is >= 1 and <= 100)
                {
                    return 100 - attribute.Current;
                }
            }

            return null;
        }
    }

    /// <summary><c>null</c> si le tampon est trop court ou ne contient aucun attribut.</summary>
    public static AtaSmartData? Parse(ReadOnlySpan<byte> sector)
    {
        if (sector.Length < MinimumSize)
        {
            return null;
        }

        var attributes = new Dictionary<byte, AtaSmartAttribute>();
        for (var i = 0; i < EntryCount; i++)
        {
            var entry = sector.Slice(HeaderSize + (i * EntrySize), EntrySize);
            var id = entry[0];
            if (id is 0 or byte.MaxValue)
            {
                continue;
            }

            var raw = BinaryPrimitives.ReadUInt32LittleEndian(entry[5..])
                | ((ulong)BinaryPrimitives.ReadUInt16LittleEndian(entry[9..]) << 32);
            attributes.TryAdd(id, new AtaSmartAttribute(id, entry[3], entry[4], raw));
        }

        return attributes.Count == 0 ? null : new AtaSmartData(attributes);
    }

    private long? Raw(byte id, int bits)
    {
        const ulong AllOnes = 0xFFFF_FFFF_FFFF;
        if (!_attributes.TryGetValue(id, out var attribute) || attribute.Raw == AllOnes)
        {
            return null;
        }

        var mask = (1UL << bits) - 1;
        var value = attribute.Raw & mask;
        return bits >= 24 && value == mask ? null : (long)value;
    }
}
