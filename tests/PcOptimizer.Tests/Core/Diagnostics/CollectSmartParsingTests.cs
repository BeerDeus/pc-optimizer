using System.Buffers.Binary;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectSmartParsingTests
{
    [Fact]
    public void Journal_NVMe_lu_champ_par_champ()
    {
        var log = NvmeSmartLog.Parse(CollectBuffers.NvmePage(0, 41, 98, 10, 7, 15_321, 2))!;
        Assert.Equal(NvmeCriticalWarning.None, log.CriticalWarning);
        Assert.False(log.AnnouncesFailure);
        Assert.Equal(41, log.TemperatureCelsius);
        Assert.Equal(98, log.SparePercent);
        Assert.Equal(10, log.SpareThresholdPercent);
        Assert.Equal(7, log.WearPercent);
        Assert.Equal(15_321, log.PowerOnHours);
        Assert.Equal(2, log.MediaErrors);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(4, true)]
    [InlineData(8, true)]
    [InlineData(16, false)]
    [InlineData(32, false)]
    [InlineData(6, true)]
    public void Seuls_les_avertissements_NVMe_graves_annoncent_une_panne(byte warning, bool expected) =>
        Assert.Equal(expected, CollectBuffers.Nvme(warning).AnnouncesFailure);

    [Fact]
    public void Page_NVMe_vide_tronquee_ou_incoherente_refusee()
    {
        Assert.Null(NvmeSmartLog.Parse([]));
        Assert.Null(NvmeSmartLog.Parse(new byte[512]));
        Assert.Null(NvmeSmartLog.Parse(CollectBuffers.NvmePage().AsSpan(0, 511)));
        Assert.Null(NvmeSmartLog.Parse(CollectBuffers.NvmePage(spare: 101)));
        var ones = new byte[512];
        Array.Fill(ones, (byte)0xFF);
        Assert.Null(NvmeSmartLog.Parse(ones));
    }

    [Fact]
    public void Temperature_NVMe_absente_reste_inconnue()
    {
        Assert.Null(NvmeSmartLog.Parse(CollectBuffers.NvmePage(celsius: -273))!.TemperatureCelsius);
        Assert.Null(NvmeSmartLog.Parse(CollectBuffers.NvmePage(celsius: 0))!.TemperatureCelsius);
        Assert.Null(NvmeSmartLog.Parse(CollectBuffers.NvmePage(celsius: 500))!.TemperatureCelsius);
    }

    [Fact]
    public void Compteur_NVMe_de_128_bits_plafonne_sans_deborder()
    {
        var page = CollectBuffers.NvmePage(hours: ulong.MaxValue);
        page[160 + 15] = 1;
        var log = NvmeSmartLog.Parse(page)!;
        Assert.Equal(long.MaxValue, log.PowerOnHours);
        Assert.Equal(long.MaxValue, log.MediaErrors);
    }

    [Fact]
    public void Requete_et_reponse_NVMe()
    {
        var query = StorageBuffers.NvmeHealthQuery(50);
        Assert.Equal(560, query.Length);
        uint[] expected = [50, 0, 3, 2, 2, 0, 40, 512, 0, 0, 0, 0];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], BinaryPrimitives.ReadUInt32LittleEndian(query.AsSpan(i * 4)));
        }

        // La réponse reprend le même en-tête, suivi de la page.
        Assert.Null(StorageBuffers.NvmeHealthResponse(query));
        CollectBuffers.NvmePage(wear: 12).CopyTo(query, 48);
        Assert.Equal(12, StorageBuffers.NvmeHealthResponse(query)!.WearPercent);
        Assert.Null(StorageBuffers.NvmeHealthResponse(query.AsSpan(0, 559)));
        Assert.Null(StorageBuffers.NvmeHealthResponse(null));

        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(24), uint.MaxValue);
        Assert.Null(StorageBuffers.NvmeHealthResponse(query));
    }

    [Fact]
    public void Attributs_SATA_lus()
    {
        var ata = CollectBuffers.Ata(
            (5, 100, 8), (9, 95, 0x0012_3400_5678), (187, 100, 1), (194, 60, 0x0014_002D_0023), (197, 100, 3), (198, 100, 4));
        Assert.Equal(6, ata.Attributes.Count);
        Assert.Equal(8, ata.ReallocatedSectors);
        Assert.Equal(3, ata.PendingSectors);
        Assert.Equal(4, ata.UncorrectableErrors);
        Assert.Equal(0x5678, ata.PowerOnHours);
        Assert.Equal(35, ata.TemperatureCelsius);
        Assert.True(ata.HasReliabilityCounters);
    }

    [Fact]
    public void Attribut_SATA_absent_ou_rempli_de_uns_inconnu()
    {
        var ata = CollectBuffers.Ata((9, 100, 0xFFFF_FFFF_FFFF), (197, 100, 0xFFFF_FFFF_FFFF));
        Assert.Null(ata.PowerOnHours);
        Assert.Null(ata.PendingSectors);
        Assert.Null(ata.ReallocatedSectors);
        Assert.Null(ata.UncorrectableErrors);
        Assert.Null(ata.TemperatureCelsius);
        Assert.Null(ata.SsdWearPercent);
        Assert.False(ata.HasReliabilityCounters);
    }

    [Fact]
    public void Second_compteur_du_constructeur_ignore_pour_les_secteurs_realloues() =>
        Assert.Equal(0, CollectBuffers.Ata((5, 100, 0x0003_0000)).ReallocatedSectors);

    [Fact]
    public void Temperature_de_flux_d_air_en_secours()
    {
        Assert.Equal(31, CollectBuffers.Ata((190, 69, 31)).TemperatureCelsius);
        Assert.Equal(31, CollectBuffers.Ata((190, 69, 31), (194, 100, 0)).TemperatureCelsius);
    }

    [Theory]
    [InlineData(231, 88, 12)]
    [InlineData(233, 97, 3)]
    [InlineData(177, 100, 0)]
    [InlineData(202, 1, 99)]
    [InlineData(231, 0, null)]
    [InlineData(233, 200, null)]
    public void Usure_SSD_d_apres_la_duree_de_vie_restante(byte id, byte current, int? expected) =>
        Assert.Equal(expected, CollectBuffers.Ata((id, current, 0)).SsdWearPercent);

    [Fact]
    public void Usure_SSD_prend_l_attribut_le_plus_fiable() =>
        Assert.Equal(20, CollectBuffers.Ata((233, 100, 5_000), (231, 80, 0)).SsdWearPercent);

    [Fact]
    public void Secteur_SMART_vide_ou_tronque_refuse()
    {
        Assert.Null(AtaSmartData.Parse(null));
        Assert.Null(AtaSmartData.Parse(new byte[512]));
        Assert.Null(AtaSmartData.Parse(CollectBuffers.AtaSector((5, 100, 1)).AsSpan(0, 361)));
        Assert.NotNull(AtaSmartData.Parse(CollectBuffers.AtaSector((5, 100, 1)).AsSpan(0, 362)));
    }
}
