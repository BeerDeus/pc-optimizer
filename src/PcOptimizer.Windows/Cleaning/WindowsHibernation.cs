using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Lecture seule de l'état de la mise en veille prolongée.</summary>
public sealed class WindowsHibernation(ISystemLocationsProvider locations) : IHibernationProbe
{
    private const byte NoBattery = 128;
    private const byte UnknownBattery = 255;

    public HibernationStatus Read() => new(ReadEnabled(), ReadFileSize(), ReadIsLaptop());

    private static bool? ReadEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");

            // Tant que le réglage n'a jamais été changé, seule la valeur par défaut existe.
            return (key?.GetValue("HibernateEnabled") ?? key?.GetValue("HibernateEnabledDefault")) is int value ? value != 0 : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    /// <summary>Taille lue dans la liste du dossier : Windows interdit d'ouvrir ce fichier.</summary>
    private long? ReadFileSize()
    {
        try
        {
            return new DirectoryInfo(locations.Get().SystemDrive)
                .EnumerateFiles("hiberfil.sys", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
                .Select(f => f.Length)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool? ReadIsLaptop() =>
        CleaningNative.GetSystemPowerStatus(out var status) && status.BatteryFlag != UnknownBattery
            ? (status.BatteryFlag & NoBattery) == 0
            : null;
}
