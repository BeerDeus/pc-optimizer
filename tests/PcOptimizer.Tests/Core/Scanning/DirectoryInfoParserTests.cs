using System.Buffers.Binary;
using System.IO;
using System.Text;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

public class DirectoryInfoParserTests
{
    private const uint Archive = 0x20;
    private static readonly DateTimeOffset Written = new(2021, 3, 4, 5, 6, 7, TimeSpan.Zero);

    [Theory]
    [InlineData(DirectoryInfoLayout.IdBoth)]
    [InlineData(DirectoryInfoLayout.Full)]
    public void Decode_plusieurs_entrees(DirectoryInfoLayout layout)
    {
        var buffer = Build(
            layout,
            new(".", 0x10, 0, 0, 0, 1),
            new("..", 0x10, 0, 0, 0, 2),
            new("été à la mer.jpg", Archive | 0x2, 0, 5000, 8192, 42),
            new("Système", 0x10 | 0x4, 0, 0, 0, 43),
            new("lien", 0x10 | 0x400, 0xA000_0003, 0, 0, 44),
            new("en ligne.docx", Archive | 0x400 | 0x40_0000, 0x9000_601A, 900_000, 0, 45));
        var entries = new List<RawEntry>();

        DirectoryInfoParser.Parse(buffer, layout, entries);

        Assert.Equal(["été à la mer.jpg", "Système", "lien", "en ligne.docx"], entries.Select(e => e.Name));
        var photo = entries[0];
        Assert.Equal((5000, 8192, true, false), (photo.LogicalSize, photo.SizeOnDisk, photo.IsHidden, photo.IsDirectory));
        Assert.Equal(Written, photo.LastWrite);
        Assert.Equal(layout == DirectoryInfoLayout.IdBoth ? 42UL : 0, photo.FileId);
        Assert.True(entries[1] is { IsDirectory: true, IsSystem: true, IsLink: false });
        Assert.True(entries[2].IsLink);
        Assert.True(entries[3] is { IsCloudOnly: true, SizeOnDisk: 0, LogicalSize: 900_000 });
    }

    [Fact]
    public void Un_petit_fichier_sans_allocation_garde_sa_taille_allouee()
    {
        var entry = DirectoryInfoParser.CreateEntry("a.txt", Archive, 0, 300, 0, 0, 0, 1);
        Assert.Equal((300, 0, false), (entry.LogicalSize, entry.SizeOnDisk, entry.IsCloudOnly));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void Une_date_invalide_reste_inconnue(long fileTime) =>
        Assert.Equal(default, DirectoryInfoParser.CreateEntry("a", Archive, 0, 1, 1, fileTime, fileTime, 1).LastWrite);

    [Fact]
    public void Un_identifiant_non_representable_est_inconnu() =>
        Assert.Equal(0UL, DirectoryInfoParser.CreateEntry("a", Archive, 0, 1, 1, 0, 0, ulong.MaxValue).FileId);

    [Theory]
    [InlineData(0, 50u)] // suivant à l'intérieur de l'entrée courante
    [InlineData(0, 1_000_000u)] // suivant hors du tampon
    [InlineData(60, 1_000_000u)] // nom plus long que le tampon
    [InlineData(60, 3u)] // nom en octets impairs
    public void Un_tampon_incoherent_est_refuse(int offset, uint value)
    {
        var buffer = Build(DirectoryInfoLayout.IdBoth, new Entry("a", Archive, 0, 1, 1, 1));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), value);
        Assert.Throws<IOException>(() => DirectoryInfoParser.Parse(buffer, DirectoryInfoLayout.IdBoth, []));
        Assert.Throws<IOException>(() => DirectoryInfoParser.Parse(new byte[10], DirectoryInfoLayout.Full, []));
    }

    private static byte[] Build(DirectoryInfoLayout layout, params Entry[] entries)
    {
        var nameOffset = layout == DirectoryInfoLayout.IdBoth ? 104 : 68;
        var buffer = new byte[4096];
        var position = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            var name = Encoding.Unicode.GetBytes(entry.Name);
            var length = (nameOffset + name.Length + 7) / 8 * 8;
            var span = buffer.AsSpan(position);
            BinaryPrimitives.WriteUInt32LittleEndian(span, i == entries.Length - 1 ? 0 : (uint)length);
            BinaryPrimitives.WriteInt64LittleEndian(span[24..], Written.ToFileTime());
            BinaryPrimitives.WriteInt64LittleEndian(span[40..], entry.Logical);
            BinaryPrimitives.WriteInt64LittleEndian(span[48..], entry.Allocated);
            BinaryPrimitives.WriteUInt32LittleEndian(span[56..], entry.Attributes);
            BinaryPrimitives.WriteUInt32LittleEndian(span[60..], (uint)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(span[64..], entry.Tag);
            if (layout == DirectoryInfoLayout.IdBoth)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(span[96..], entry.Id);
            }

            name.CopyTo(span[nameOffset..]);
            position += length;
        }

        return buffer;
    }

    private sealed record Entry(string Name, uint Attributes, uint Tag, long Logical, long Allocated, ulong Id);
}
