using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectStorageAssemblyTests
{
    [Theory]
    // Réponses franches
    [InlineData(BusKind.Nvme, null, null, MediaKind.Unknown, false, MediaKind.Ssd)]
    [InlineData(BusKind.Sata, false, true, MediaKind.Ssd, false, MediaKind.Ssd)]
    [InlineData(BusKind.Sata, true, false, MediaKind.Hdd, false, MediaKind.Hdd)]
    [InlineData(BusKind.Sata, true, null, MediaKind.Unknown, false, MediaKind.Hdd)]
    // Secours
    [InlineData(BusKind.Sata, null, null, MediaKind.Hdd, false, MediaKind.Hdd)]
    [InlineData(BusKind.Sata, null, true, MediaKind.Unknown, false, MediaKind.Ssd)]
    [InlineData(BusKind.Sata, null, false, MediaKind.Unknown, false, MediaKind.Unknown)]
    [InlineData(BusKind.Usb, null, true, MediaKind.Unknown, false, MediaKind.Unknown)]
    [InlineData(BusKind.Usb, true, false, MediaKind.Unknown, false, MediaKind.Hdd)]
    // Contradiction
    [InlineData(BusKind.Sata, true, true, MediaKind.Ssd, false, MediaKind.Unknown)]
    [InlineData(BusKind.Sata, false, true, MediaKind.Hdd, false, MediaKind.Unknown)]
    // Clés et cartes
    [InlineData(BusKind.Usb, true, false, MediaKind.Unknown, true, MediaKind.Unknown)]
    [InlineData(BusKind.Sd, false, true, MediaKind.Ssd, false, MediaKind.Unknown)]
    // Virtuel et RAID
    [InlineData(BusKind.Virtual, false, true, MediaKind.Ssd, false, MediaKind.Unknown)]
    [InlineData(BusKind.Raid, false, null, MediaKind.Unknown, false, MediaKind.Unknown)]
    [InlineData(BusKind.Raid, false, true, MediaKind.Unknown, false, MediaKind.Ssd)]
    [InlineData(BusKind.Raid, false, null, MediaKind.Ssd, false, MediaKind.Ssd)]
    [InlineData(BusKind.Raid, true, null, MediaKind.Unknown, false, MediaKind.Unknown)]
    [InlineData(BusKind.Raid, true, null, MediaKind.Hdd, false, MediaKind.Hdd)]
    public void SSD_ou_disque_dur(
        BusKind bus, bool? seek, bool? trim, MediaKind windows, bool removable, MediaKind expected) =>
        Assert.Equal(expected, DiskMediaResolver.Resolve(bus, seek, trim, windows, removable));

    [Fact]
    public void Assemblage_des_disques_et_des_volumes()
    {
        var snapshot = StorageAssembler.Assemble(
            [
                new DiskProbe
                {
                    Number = 1,
                    Device = new StorageDeviceDescriptor("WDC WD10", BusKind.Sata, false),
                    SeekPenalty = true,
                    SizeBytes = 1000,
                    Health = new DiskHealthProbe { PredictsFailure = false, Ata = CollectBuffers.Ata((197, 100, 5)) },
                },
                new DiskProbe
                {
                    Number = 0,
                    Device = new StorageDeviceDescriptor("Samsung", BusKind.Nvme, false),
                    Health = new DiskHealthProbe { Nvme = CollectBuffers.Nvme() },
                },
            ],
            [
                new WindowsDiskStatus { Number = 0, Model = "Autre nom", SizeBytes = 500, Media = MediaKind.Ssd, Health = HealthState.Healthy },
                new WindowsDiskStatus { Number = 4, Model = "Membre", Bus = BusKind.Sata, Media = MediaKind.Hdd, Health = HealthState.Unhealthy },
            ],
            [
                new VolumeInfo { Root = @"E:\", DiskNumbers = [1, 0] },
                new VolumeInfo { Root = @"C:\", DiskNumbers = [0], IsSystem = true },
            ]);

        Assert.Equal([0, 1, 4], snapshot.Disks.Select(d => d.Number));
        Assert.Equal([@"C:\", @"E:\"], snapshot.Volumes.Select(v => v.Root));
        var (ssd, hdd, member) = (snapshot.Disks[0], snapshot.Disks[1], snapshot.Disks[2]);
        Assert.Equal("Samsung", ssd.Model);
        Assert.Equal(500, ssd.SizeBytes);
        Assert.Equal(["C:", "E:"], ssd.DriveLetters);
        Assert.Equal(HealthState.Healthy, ssd.Health.State);
        Assert.Equal(MediaKind.Hdd, hdd.Media);
        Assert.Equal(["E:"], hdd.DriveLetters);
        Assert.Equal(HealthState.Warning, hdd.Health.State);
        Assert.Equal(HealthState.Unhealthy, member.Health.State);
        Assert.Null(member.IsRemovable);
        Assert.Equal(HealthState.Warning, snapshot.HealthOf(snapshot.FindVolume(@"E:\Jeux")!));
    }

    [Fact]
    public void Attributs_SATA_ignores_sur_une_autre_connexion()
    {
        var disk = StorageAssembler.Assemble(
            [
                new DiskProbe
                {
                    Number = 0,
                    Device = new StorageDeviceDescriptor("X", BusKind.Usb, false),
                    Health = new DiskHealthProbe { Ata = CollectBuffers.Ata((197, 100, 5)) },
                },
            ],
            [],
            []).Disks[0];
        Assert.Equal(HealthState.Unknown, disk.Health.State);
        Assert.True(disk.IsRemovable);
    }

    [Fact]
    public void Donnees_administrateur_rattachees_au_bon_disque()
    {
        const string Id = @"SCSI\DISK&VEN_WDC&PROD_WD10\4&1234&0&000000";
        PropertyRow[] drives =
        [
            CollectBuffers.Row(("Index", 0u), ("PNPDeviceID", @"SCSI\DISK&VEN_NVME&PROD_SAMSUNG\5&AB&0&000000")),
            CollectBuffers.Row(("Index", 3u), ("PNPDeviceID", Id)),
        ];
        var deep = DeepDiskReadings.Combine(
            new Dictionary<int, PropertyRow>
            {
                [3] = CollectBuffers.Row(("Temperature", (byte)38), ("Wear", (byte)0), ("PowerOnHours", 4000u), ("ReadErrorsUncorrected", 0ul)),
            },
            [
                CollectBuffers.Row(("InstanceName", Id.ToLowerInvariant() + "_0"), ("PredictFailure", true)),
                CollectBuffers.Row(("InstanceName", @"SCSI\Inconnu_0"), ("PredictFailure", true)),
            ],
            [CollectBuffers.Row(("InstanceName", Id + "_0"), ("VendorSpecific", CollectBuffers.AtaSector((5, 90, 12))))],
            drives);
        Assert.Equal([3], deep.Keys);

        var health = StorageAssembler.AssembleDeepHealth(
            [new DiskProbe { Number = 0 }, new DiskProbe { Number = 3, Health = new DiskHealthProbe { PredictsFailure = false } }], [], deep);
        Assert.Equal(HealthState.Unknown, health[0].State);
        Assert.Equal(HealthState.Unhealthy, health[3].State);
        Assert.Equal(12, health[3].ReallocatedSectors);
        Assert.Equal(38, health[3].TemperatureCelsius);
        Assert.Equal(4000, health[3].PowerOnHours);
        Assert.Equal(0, health[3].UncorrectableErrors);
        Assert.Null(health[3].WearPercent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("_0")]
    [InlineData("SansSuffixe")]
    public void Instance_SMART_non_reconnue_ignoree(string? name) =>
        Assert.Null(HardwareRows.DiskNumberOf(name, [CollectBuffers.Row(("Index", 0u), ("PNPDeviceID", "X"))]));
}
