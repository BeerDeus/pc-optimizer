using System.Buffers.Binary;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectHardwareTests
{
    [Fact]
    public void Barrettes_a_la_vitesse_reelle_la_plus_basse()
    {
        var modules = MemoryModules.Read(
            [
                CollectBuffers.Row(("ConfiguredClockSpeed", 2666u), ("Speed", 3200u), ("SMBIOSMemoryType", 26u)),
                CollectBuffers.Row(("ConfiguredClockSpeed", 0u), ("Speed", 3000u), ("SMBIOSMemoryType", 26u)),
            ],
            [CollectBuffers.Row(("Use", (ushort)3), ("MemoryDevices", (ushort)4)), CollectBuffers.Row(("Use", (ushort)6), ("MemoryDevices", (ushort)1))]);
        Assert.Equal(new MemoryModules("DDR4", 2666, 2, 4), modules);
    }

    [Fact]
    public void Barrettes_inconnues_ou_incoherentes()
    {
        Assert.Equal(new MemoryModules(null, null, null, null), MemoryModules.Read(null, null));
        Assert.Equal(new MemoryModules(null, null, null, null), MemoryModules.Read([], []));
        var virtualMachine = MemoryModules.Read(
            [CollectBuffers.Row(("Speed", null), ("SMBIOSMemoryType", 2u)), CollectBuffers.Row(("SMBIOSMemoryType", 0u))],
            [CollectBuffers.Row(("Use", (ushort)3), ("MemoryDevices", (ushort)1))]);
        Assert.Equal(new MemoryModules(null, null, 2, null), virtualMachine);
    }

    [Theory]
    [InlineData(24L, "DDR3")]
    [InlineData(34L, "DDR5")]
    [InlineData(35L, "LPDDR5")]
    [InlineData(2L, null)]
    [InlineData(null, null)]
    public void Type_de_memoire(long? code, string? expected) => Assert.Equal(expected, MemoryModules.TypeName(code));

    [Fact]
    public void Carte_graphique_sans_memoire_estimee()
    {
        var gpus = HardwareRows.Gpus(
            [
                CollectBuffers.Row(
                    ("Name", "NVIDIA GeForce RTX 3060"), ("DriverVersion", "31.0.15"), ("DriverDate", "20240115000000.000000-000"),
                    ("PNPDeviceID", @"PCI\A"), ("AdapterRAM", uint.MaxValue)),
                CollectBuffers.Row(("Name", "Intel UHD"), ("PNPDeviceID", @"PCI\B"), ("AdapterRAM", 1024u)),
                CollectBuffers.Row(("Name", " ")),
            ],
            id => id == @"PCI\A" ? 12L << 30 : null);
        Assert.Equal(2, gpus.Count);
        Assert.Equal(12L << 30, gpus[0].DedicatedMemoryBytes);
        Assert.Equal(new DateTime(2024, 1, 15), gpus[0].DriverDate!.Value.DateTime);
        Assert.Null(gpus[1].DedicatedMemoryBytes);
        Assert.Null(gpus[1].DriverDate);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2024")]
    [InlineData("abcdefgh")]
    [InlineData("16010101000000.000000-000")]
    public void Date_WMI_invalide_inconnue(string? value) => Assert.Null(HardwareRows.WmiDate(value));

    [Fact]
    public void Disques_vus_par_Windows()
    {
        var disks = HardwareRows.PhysicalDisks(
        [
            CollectBuffers.Row(("DeviceId", "0"), ("FriendlyName", "Samsung"), ("BusType", (ushort)17), ("Size", 512ul), ("MediaType", (ushort)4), ("HealthStatus", (ushort)0)),
            CollectBuffers.Row(("DeviceId", "1"), ("MediaType", (ushort)3), ("HealthStatus", (ushort)2)),
            CollectBuffers.Row(("DeviceId", "2"), ("MediaType", (ushort)0), ("HealthStatus", (ushort)5)),
            CollectBuffers.Row(("DeviceId", "{abc}"), ("HealthStatus", (ushort)2)),
        ]);
        Assert.Equal(3, disks.Count);
        Assert.Equal(
            new WindowsDiskStatus { Number = 0, Model = "Samsung", Bus = BusKind.Nvme, SizeBytes = 512, Media = MediaKind.Ssd, Health = HealthState.Healthy },
            disks[0]);
        Assert.Equal((MediaKind.Hdd, HealthState.Unhealthy), (disks[1].Media, disks[1].Health));
        Assert.Equal((MediaKind.Unknown, HealthState.Unknown), (disks[2].Media, disks[2].Health));
    }

    [Fact]
    public void Compteurs_de_fiabilite_absents_inconnus()
    {
        Assert.Equal(new ReliabilityCounters(), HardwareRows.Reliability(CollectBuffers.Row(("Temperature", (byte)0), ("Wear", null))));
        Assert.Equal(
            new ReliabilityCounters { TemperatureCelsius = 40, WearPercent = 12, PowerOnHours = 10, UncorrectedErrors = 3 },
            HardwareRows.Reliability(CollectBuffers.Row(
                ("Temperature", (byte)40), ("Wear", (byte)12), ("PowerOnHours", 10u), ("ReadErrorsUncorrected", 1ul), ("WriteErrorsUncorrected", 3ul))));
    }

    [Theory]
    [InlineData(3252u, 52)] // 52,05 °C
    [InlineData(3010u, null)] // zone factice
    [InlineData(2982u, null)]
    [InlineData(2732u, null)] // 0 °C
    [InlineData(0u, null)]
    [InlineData(4500u, null)]
    public void Temperature_du_processeur_plausible(uint raw, int? expected) =>
        Assert.Equal(expected, HardwareRows.CpuTemperature([CollectBuffers.Row(("CurrentTemperature", raw))]));

    [Fact]
    public void Zone_nommee_processeur_prioritaire()
    {
        PropertyRow[] zones =
        [
            CollectBuffers.Row(("InstanceName", @"ACPI\ThermalZone\TZ00_0"), ("CurrentTemperature", 3432u)),
            CollectBuffers.Row(("InstanceName", @"ACPI\ThermalZone\CPUZ_0"), ("CurrentTemperature", 3232u)),
        ];
        Assert.Equal(50, HardwareRows.CpuTemperature(zones));
        Assert.Equal(70, HardwareRows.CpuTemperature(zones[..1]));
        Assert.Null(HardwareRows.CpuTemperature([CollectBuffers.Row(("CurrentTemperature", 3432u), ("CriticalTripPoint", 3400u))]));
        Assert.Null(HardwareRows.CpuTemperature([]));
    }

    [Theory]
    [InlineData("Windows 10 Home", "Core", "Client", 22631, "Windows 11 Famille")]
    [InlineData("Windows 10 Pro", "Professional", "Client", 19045, "Windows 10 Professionnel")]
    [InlineData("Windows 10 Pro", "Professional", null, 22000, "Windows 11 Professionnel")]
    [InlineData("Windows 10 X", "Inédite", "Client", 26100, "Windows 11")]
    [InlineData("Windows Server 2022 Datacenter", "ServerDatacenter", "Server", 20348, "Windows Server 2022 Datacenter")]
    [InlineData("Windows Server 2025", "ServerDatacenter", null, 26100, "Windows Server 2025")]
    [InlineData("Windows 7", "Core", "Client", 7601, "Windows 7")]
    [InlineData(null, null, null, 26100, "Windows 11")]
    [InlineData(null, null, null, null, null)]
    public void Nom_de_Windows(string? product, string? edition, string? type, int? build, string? expected) =>
        Assert.Equal(expected, SystemFacts.WindowsName(product, edition, type, build));

    [Theory]
    [InlineData(1, null, 1, true)]
    [InlineData(1, null, null, true)]
    [InlineData(1, null, 0, false)]
    [InlineData(1, 0, 1, false)]
    [InlineData(0, null, 1, false)]
    [InlineData(null, null, 1, null)]
    public void Demarrage_rapide(int? hiberboot, int? policy, int? hibernate, bool? expected) =>
        Assert.Equal(expected, SystemFacts.FastStartup(hiberboot, policy, hibernate));

    [Fact]
    public void Portable_ou_fixe()
    {
        Assert.True(SystemFacts.IsLaptop([10], false));
        Assert.False(SystemFacts.IsLaptop([3], true)); // onduleur
        Assert.True(SystemFacts.IsLaptop([1], true));
        Assert.False(SystemFacts.IsLaptop([], false));
        Assert.Null(SystemFacts.IsLaptop([2], null));
        Assert.Null(SystemFacts.HasBattery(255));
        Assert.False(SystemFacts.HasBattery(128));
        Assert.True(SystemFacts.HasBattery(9));
    }

    [Fact]
    public void Coeurs_physiques_comptes()
    {
        var buffer = new byte[48 + 32 + 48];
        Entry(0, 0, 48);
        Entry(48, 2, 32);
        Entry(80, 0, 48);
        Assert.Equal(2, ProcessorTopology.CountCores(buffer));
        Assert.Equal(1, ProcessorTopology.CountCores(buffer.AsSpan(0, 100)));
        Assert.Null(ProcessorTopology.CountCores([]));
        Assert.Null(ProcessorTopology.CountCores(new byte[64]));

        void Entry(int offset, uint relation, uint size)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), relation);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), size);
        }
    }

    [Fact]
    public void Valeurs_WMI_de_tous_types()
    {
        var row = CollectBuffers.Row(("a", 5ul), ("b", "12"), ("c", ulong.MaxValue), ("d", "x"), ("e", null), ("f", true), ("g", new ushort[] { 3, 10 }));
        Assert.Equal(5, row.Number("a"));
        Assert.Equal(12, row.Number("b"));
        Assert.Null(row.Number("c"));
        Assert.Null(row.Number("d"));
        Assert.Null(row.Number("e"));
        Assert.Null(row.Number("absent"));
        Assert.True(row.Flag("f"));
        Assert.Null(row.Flag("a"));
        Assert.Equal([3, 10], row.Numbers("g"));
        Assert.Empty(row.Numbers("a"));
        Assert.Null(row.Bytes("g"));
    }
}
