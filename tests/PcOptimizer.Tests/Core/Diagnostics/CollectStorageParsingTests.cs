using System.Buffers.Binary;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectStorageParsingTests
{
    [Fact]
    public void Descripteur_de_disque_nettoye()
    {
        var device = StorageBuffers.DeviceDescriptor(CollectBuffers.DeviceDescriptor("NVMe", "Samsung  SSD 980 1TB   ", 17))!;
        Assert.Equal("Samsung SSD 980 1TB", device.Model);
        Assert.Equal(BusKind.Nvme, device.Bus);
        Assert.False(device.RemovableMedia);

        device = StorageBuffers.DeviceDescriptor(CollectBuffers.DeviceDescriptor("SanDisk ", "Ultra", 7, removable: true))!;
        Assert.Equal("SanDisk Ultra", device.Model);
        Assert.Equal(BusKind.Usb, device.Bus);
        Assert.True(device.RemovableMedia);
    }

    [Fact]
    public void Descripteur_incomplet_sans_exception()
    {
        Assert.Null(StorageBuffers.DeviceDescriptor(null));
        Assert.Null(StorageBuffers.DeviceDescriptor(new byte[31]));
        Assert.Null(StorageBuffers.DeviceDescriptor(CollectBuffers.DeviceDescriptor(null, null, 11))!.Model);

        var buffer = CollectBuffers.DeviceDescriptor(null, "WDC", 11);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), 100_000);
        Assert.Null(StorageBuffers.DeviceDescriptor(buffer)!.Model);
    }

    [Theory]
    [InlineData(3, "WDC WD10", BusKind.Sata)]
    [InlineData(11, "WDC WD10", BusKind.Sata)]
    [InlineData(8, "Intel Raid 1", BusKind.Raid)]
    [InlineData(10, "Msft Virtual Disk", BusKind.Virtual)]
    [InlineData(11, "VBOX HARDDISK", BusKind.Virtual)]
    [InlineData(16, "Storage Space", BusKind.Virtual)]
    [InlineData(12, "SD Card", BusKind.Sd)]
    [InlineData(1, "Quelconque", BusKind.Other)]
    [InlineData(0, null, BusKind.Unknown)]
    [InlineData(null, null, BusKind.Unknown)]
    public void Connexion_du_disque(int? value, string? model, BusKind expected) =>
        Assert.Equal(expected, StorageBuffers.Bus((uint?)value, model));

    [Fact]
    public void Volume_reparti_sur_plusieurs_disques()
    {
        var buffer = Extents(3, 2, 5, 2);
        Assert.Equal([2, 5], StorageBuffers.DiskExtents(buffer));
        Assert.Equal([2], StorageBuffers.DiskExtents(buffer.AsSpan(0, 40)));
        Assert.Empty(StorageBuffers.DiskExtents(null));
        Assert.Empty(StorageBuffers.DiskExtents(new byte[8]));
        Assert.Equal([1], StorageBuffers.DiskExtents(Extents(uint.MaxValue, 1)));
    }

    [Fact]
    public void Booleens_et_taille()
    {
        var flag = new byte[12];
        Assert.False(StorageBuffers.FlagDescriptor(flag));
        flag[8] = 1;
        Assert.True(StorageBuffers.FlagDescriptor(flag));
        Assert.Null(StorageBuffers.FlagDescriptor(null));

        var geometry = new byte[40];
        Assert.Null(StorageBuffers.DiskSize(geometry));
        BinaryPrimitives.WriteInt64LittleEndian(geometry.AsSpan(24), 1_000_204_886_016);
        Assert.Equal(1_000_204_886_016, StorageBuffers.DiskSize(geometry));
        Assert.Null(StorageBuffers.DiskSize(geometry.AsSpan(0, 31)));
    }

    [Fact]
    public void Temperature_la_plus_haute_hors_valeurs_absentes()
    {
        Assert.Equal(47, StorageBuffers.Temperature(Temperatures(39, 47, short.MinValue, 0)));
        Assert.Null(StorageBuffers.Temperature(Temperatures(short.MinValue)));
        Assert.Null(StorageBuffers.Temperature(Temperatures()));
        Assert.Null(StorageBuffers.Temperature(null));
        Assert.Equal(39, StorageBuffers.Temperature(Temperatures(39, 47).AsSpan(0, 40)));
    }

    [Fact]
    public void Numeros_des_disques_dans_la_liste_des_peripheriques() =>
        Assert.Equal(
            [0, 2, 11],
            StorageBuffers.PhysicalDriveNumbers("C:\0PhysicalDrive11\0PhysicalDrive0\0PhysicalDriveX\0HarddiskVolume3\0physicaldrive2\0\0"));

    private static byte[] Extents(uint count, params int[] disks)
    {
        var buffer = new byte[8 + (disks.Length * 24)];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, count);
        for (var i = 0; i < disks.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(8 + (i * 24)), disks[i]);
        }

        return buffer;
    }

    private static byte[] Temperatures(params short[] values)
    {
        var buffer = new byte[24 + (values.Length * 16)];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)values.Length);
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(24 + (i * 16) + 2), values[i]);
        }

        return buffer;
    }
}
