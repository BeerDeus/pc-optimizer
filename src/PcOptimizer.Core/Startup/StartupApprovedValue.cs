using System.Buffers.Binary;

namespace PcOptimizer.Core.Startup;

/// <param name="IsEnabled">Vrai aussi quand la valeur n'existe pas : c'est la règle de Windows.</param>
/// <param name="DisabledAt">Date de désactivation, si elle a été enregistrée.</param>
public sealed record StartupApprovedState(bool IsEnabled, DateTimeOffset? DisabledAt);

/// <summary>
/// Valeur binaire « StartupApproved » utilisée par le Gestionnaire des tâches, sur 12 octets : l'état dans le premier,
/// trois octets nuls, puis la date de désactivation (FILETIME, petit-boutiste).
/// Premier octet pair = activé (0x02, 0x06), impair = désactivé (0x03, 0x07).
/// </summary>
public static class StartupApprovedValue
{
    public const int Length = 12;

    private const int DateOffset = 4;
    private const byte DisabledBit = 0x01;
    private const byte DefaultFamily = 0x02;

    public static StartupApprovedState Decode(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty || (value[0] & DisabledBit) == 0)
        {
            return new(true, null);
        }

        return new(false, value.Length >= Length ? ReadDate(value.Slice(DateOffset, sizeof(long))) : null);
    }

    /// <param name="enabled">État voulu.</param>
    /// <param name="now">Date enregistrée en cas de désactivation.</param>
    /// <param name="previous">Valeur actuelle : tout ce qui n'est ni l'état ni la date est conservé tel quel.</param>
    public static byte[] Encode(bool enabled, DateTimeOffset now, ReadOnlySpan<byte> previous = default)
    {
        var value = new byte[Math.Max(Length, previous.Length)];
        previous.CopyTo(value);
        var family = (byte)(value[0] & ~DisabledBit);
        value[0] = (byte)((family == 0 ? DefaultFamily : family) | (enabled ? 0 : DisabledBit));
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(DateOffset), enabled ? 0 : now.ToFileTime());
        return value;
    }

    private static DateTimeOffset? ReadDate(ReadOnlySpan<byte> bytes)
    {
        var ticks = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        if (ticks <= 0)
        {
            return null;
        }

        try
        {
            return DateTimeOffset.FromFileTime(ticks).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
