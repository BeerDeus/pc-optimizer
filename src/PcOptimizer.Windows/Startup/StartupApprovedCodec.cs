using System.Buffers.Binary;

namespace PcOptimizer.Windows.Startup;

/// <summary>
/// Valeur StartupApproved : octet 0 = état (bit de poids faible à 1 = désactivé), octets 4 à 11 = date de désactivation.
/// </summary>
internal static class StartupApprovedCodec
{
    private const int Length = 12;
    private const int DateOffset = 4;
    private const byte Enabled = 2;

    /// <summary>Sans valeur, Windows lance le programme.</summary>
    public static bool IsEnabled(byte[]? value) => value is null or { Length: 0 } || (value[0] & 1) == 0;

    /// <summary>Change l'état et la date, et garde tous les autres octets de l'ancienne valeur.</summary>
    public static byte[] Write(byte[]? previous, bool enabled, DateTime utcNow)
    {
        var value = new byte[Math.Max(Length, previous?.Length ?? 0)];
        previous?.CopyTo(value, 0);
        var state = (byte)(value[0] & ~1);
        value[0] = (byte)((state == 0 ? Enabled : state) | (enabled ? 0 : 1));
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(DateOffset), enabled ? 0 : utcNow.ToFileTimeUtc());
        return value;
    }
}
