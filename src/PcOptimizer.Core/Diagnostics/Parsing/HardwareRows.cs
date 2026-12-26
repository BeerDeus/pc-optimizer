using System.Globalization;
using PcOptimizer.Core.Diagnostics.Collecting;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Barrettes de mémoire, telles que déclarées par le micrologiciel.</summary>
public sealed record MemoryModules(string? Type, int? SpeedMegahertz, int? ModuleCount, int? SlotCount)
{
    /// <param name="modules">Win32_PhysicalMemory (<c>null</c> si illisible).</param>
    /// <param name="arrays">Win32_PhysicalMemoryArray (<c>null</c> si illisible).</param>
    public static MemoryModules Read(IReadOnlyList<PropertyRow>? modules, IReadOnlyList<PropertyRow>? arrays)
    {
        const int SystemMemory = 3;
        var types = (modules ?? []).Select(m => TypeName(m.Number("SMBIOSMemoryType"))).OfType<string>().Distinct().ToList();
        // Toutes les barrettes tournent à la vitesse de la plus lente. « Configured » est la vitesse réelle,
        // « Speed » seulement celle dont la barrette est capable.
        var speeds = (modules ?? [])
            .Select(m => Plausible.Positive(m.Number("ConfiguredClockSpeed")) ?? Plausible.Positive(m.Number("Speed")))
            .Where(s => s is < 100_000)
            .ToList();
        var slots = (arrays ?? [])
            .Where(a => a.Number("Use") is null or SystemMemory)
            .Sum(a => a.Number("MemoryDevices") ?? 0);
        var count = modules?.Count ?? 0;
        return new MemoryModules(
            types.Count == 1 ? types[0] : null,
            speeds.Count == 0 ? null : (int?)speeds.Min(),
            count == 0 ? null : count,
            // Moins d'emplacements que de barrettes : déclaration incohérente, donc inconnue.
            slots > 0 && slots >= count ? (int)slots : null);
    }

    /// <summary>Codes « Memory Type » de la norme SMBIOS.</summary>
    public static string? TypeName(long? code) => code switch
    {
        20 => "DDR",
        21 or 22 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => null,
    };
}

public static class HardwareRows
{
    /// <param name="controllers">Win32_VideoController.</param>
    /// <param name="readMemoryBytes">Mémoire dédiée d'après l'identifiant PnP ; AdapterRAM est plafonnée à 4 Go et n'est jamais utilisée.</param>
    public static IReadOnlyList<GpuInfo> Gpus(IReadOnlyList<PropertyRow> controllers, Func<string, long?> readMemoryBytes) =>
    [
        .. from row in controllers
           let name = row.Text("Name")
           where name is not null
           select new GpuInfo
           {
               Name = name,
               DriverVersion = row.Text("DriverVersion"),
               DriverDate = WmiDate(row.Text("DriverDate")),
               DedicatedMemoryBytes = row.Text("PNPDeviceID") is { } id ? Plausible.Positive(readMemoryBytes(id)) : null,
           },
    ];

    /// <summary>
    /// Jour d'une date WMI (« 20240115000000.000000-000 »). Seul le jour a un sens pour un pilote :
    /// il est gardé tel quel, sans décalage de fuseau horaire.
    /// </summary>
    public static DateTimeOffset? WmiDate(string? value) =>
        value is { Length: >= 8 }
        && DateTime.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        && day.Year > 1980
            ? new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day))
            : null;

    /// <summary>Types de châssis SMBIOS (Win32_SystemEnclosure).</summary>
    public static IReadOnlyList<int> ChassisTypes(IReadOnlyList<PropertyRow> enclosures) =>
        [.. enclosures.SelectMany(e => e.Numbers("ChassisTypes"))];

    /// <summary>MSFT_PhysicalDisk.</summary>
    public static IReadOnlyList<WindowsDiskStatus> PhysicalDisks(IReadOnlyList<PropertyRow> disks) =>
    [
        .. from row in disks
           let number = row.Number("DeviceId")
           where number is >= 0 and <= int.MaxValue
           let model = row.Text("FriendlyName") ?? row.Text("Model")
           select new WindowsDiskStatus
           {
               Number = (int)number,
               Model = model,
               Bus = StorageBuffers.Bus((uint?)row.Number("BusType"), model),
               SizeBytes = Plausible.Positive(row.Number("Size")),
               Media = row.Number("MediaType") switch
               {
                   3 => MediaKind.Hdd,
                   4 or 5 => MediaKind.Ssd,
                   _ => MediaKind.Unknown,
               },
               Health = row.Number("HealthStatus") switch
               {
                   0 => HealthState.Healthy,
                   1 => HealthState.Warning,
                   2 => HealthState.Unhealthy,
                   _ => HealthState.Unknown,
               },
           },
    ];

    /// <summary>MSFT_StorageReliabilityCounter.</summary>
    public static ReliabilityCounters Reliability(PropertyRow row)
    {
        var errors = new[] { row.Number("ReadErrorsUncorrected"), row.Number("WriteErrorsUncorrected") }.OfType<long>().ToList();
        return new ReliabilityCounters
        {
            TemperatureCelsius = Plausible.DiskTemperature(row.Number("Temperature")),
            WearPercent = row.Number("Wear") is >= 0 and <= 255 and { } wear ? (int)wear : null,
            PowerOnHours = Plausible.Positive(row.Number("PowerOnHours")),
            UncorrectedErrors = errors.Count == 0 ? null : errors.Max(),
        };
    }

    /// <summary>
    /// Relie un nom d'instance SMART (« SCSI\DISK&amp;VEN_…\4&amp;…_0 ») au numéro de disque de Win32_DiskDrive.
    /// Le nom d'instance est l'identifiant PnP suivi de « _ » et d'un numéro.
    /// </summary>
    public static int? DiskNumberOf(string? instanceName, IReadOnlyList<PropertyRow> drives)
    {
        var separator = instanceName?.LastIndexOf('_') ?? -1;
        if (separator <= 0)
        {
            return null;
        }

        var device = instanceName![..separator];
        return (int?)drives
            .FirstOrDefault(d => string.Equals(d.Text("PNPDeviceID"), device, StringComparison.OrdinalIgnoreCase))
            ?.Number("Index");
    }

    /// <summary>
    /// Température du processeur d'après les zones thermiques ACPI (dixièmes de kelvin), ou <c>null</c>.
    /// Beaucoup de cartes mères déclarent une zone factice : les valeurs figées connues et invraisemblables sont écartées.
    /// </summary>
    public static int? CpuTemperature(IReadOnlyList<PropertyRow> zones)
    {
        long[] placeholders = [2982, 3010];
        var plausible = (
            from zone in zones
            let raw = zone.Number("CurrentTemperature")
            where raw is not null && !placeholders.Contains(raw.Value)
            let celsius = (int)Math.Round((raw.Value - 2731.5) / 10)
            where celsius is >= 15 and <= 110
            let critical = zone.Number("CriticalTripPoint")
            where critical is null or 0 || raw < critical
            select (Name: zone.Text("InstanceName") ?? string.Empty, Celsius: celsius)).ToList();
        var named = plausible.Where(z => z.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)).ToList();
        var candidates = named.Count > 0 ? named : plausible;
        return candidates.Count == 0 ? null : candidates.Max(z => z.Celsius);
    }
}
