using System.Buffers.Binary;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Octet « Critical Warning » du journal de santé NVMe.</summary>
[Flags]
public enum NvmeCriticalWarning : byte
{
    None = 0,
    SpareBelowThreshold = 1,
    Temperature = 2,
    ReliabilityDegraded = 4,
    ReadOnly = 8,
    VolatileBackupFailed = 16,
    PersistentMemoryUnreliable = 32,
}

/// <summary>Journal de santé NVMe (page 0x02).</summary>
public sealed record NvmeSmartLog
{
    public const int PageSize = 512;
    public const byte LogPageId = 0x02;

    private const NvmeCriticalWarning Severe =
        NvmeCriticalWarning.SpareBelowThreshold | NvmeCriticalWarning.ReliabilityDegraded | NvmeCriticalWarning.ReadOnly;

    public required NvmeCriticalWarning CriticalWarning { get; init; }

    public int? TemperatureCelsius { get; init; }

    public required int SparePercent { get; init; }

    public required int SpareThresholdPercent { get; init; }

    /// <summary>Peut dépasser 100 ; plafonné à 255 par la norme.</summary>
    public required int WearPercent { get; init; }

    public required long PowerOnHours { get; init; }

    /// <summary>Erreurs d'intégrité que le disque n'a pas pu corriger.</summary>
    public required long MediaErrors { get; init; }

    public bool AnnouncesFailure => (CriticalWarning & Severe) != 0;

    /// <summary><c>null</c> si la page est trop courte, vide ou incohérente (certains pilotes répondent « succès » sans données).</summary>
    public static NvmeSmartLog? Parse(ReadOnlySpan<byte> page)
    {
        if (page.Length < PageSize)
        {
            return null;
        }

        page = page[..PageSize];
        var spare = page[3];
        var threshold = page[4];
        if (!page.ContainsAnyExcept((byte)0) || spare > 100 || threshold > 100)
        {
            return null;
        }

        return new NvmeSmartLog
        {
            CriticalWarning = (NvmeCriticalWarning)page[0],
            TemperatureCelsius = Plausible.DiskTemperature(BinaryPrimitives.ReadUInt16LittleEndian(page[1..]) - 273),
            SparePercent = spare,
            SpareThresholdPercent = threshold,
            WearPercent = page[5],
            PowerOnHours = ReadCounter(page[128..]),
            MediaErrors = ReadCounter(page[160..]),
        };
    }

    /// <summary>Compteur sur 128 bits, ramené à la valeur maximale d'un <c>long</c> s'il déborde.</summary>
    private static long ReadCounter(ReadOnlySpan<byte> source)
    {
        var value = BinaryPrimitives.ReadUInt128LittleEndian(source);
        return value > (UInt128)long.MaxValue ? long.MaxValue : (long)value;
    }
}
