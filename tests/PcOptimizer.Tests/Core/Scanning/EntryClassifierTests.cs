using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

public class EntryClassifierTests
{
    private const uint Archive = 0x20;
    private const uint Directory = 0x10;
    private const uint Reparse = 0x400;
    private const uint Offline = 0x1000;
    private const uint Sparse = 0x200;
    private const uint RecallOnOpen = 0x4_0000;
    private const uint RecallOnDataAccess = 0x40_0000;

    [Theory]
    [InlineData(Directory | Reparse, 0xA000_0003)] // junction ou point de montage
    [InlineData(Directory | Reparse, 0xA000_000C)] // lien symbolique vers un dossier
    [InlineData(Archive | Reparse, 0xA000_000C)] // lien symbolique vers un fichier
    [InlineData(Archive | Reparse, 0xA000_001D)] // lien symbolique WSL
    public void Un_lien_est_reconnu(uint attributes, uint tag)
    {
        Assert.Equal(new EntryTraits(IsLink: true, IsCloudOnly: false), EntryClassifier.Classify(attributes, tag));
        Assert.False(EntryClassifier.IsContentReadable(attributes, tag));
    }

    [Theory]
    [InlineData(0x9000_001A)]
    [InlineData(0x9000_101A)]
    [InlineData(0x9000_601A)]
    [InlineData(0x9000_F01A)]
    public void Un_fichier_OneDrive_present_sur_le_disque_est_un_fichier_normal(uint tag)
    {
        Assert.True(EntryClassifier.IsCloudTag(tag));
        Assert.Equal(default, EntryClassifier.Classify(Archive | Reparse, tag));
        Assert.True(EntryClassifier.IsContentReadable(Archive | Reparse, tag));
        Assert.Equal(default, EntryClassifier.Classify(Directory | Reparse, tag));
    }

    [Theory]
    [InlineData(RecallOnDataAccess)]
    [InlineData(RecallOnOpen)]
    [InlineData(Offline)]
    [InlineData(RecallOnDataAccess | Offline | Sparse)]
    public void Un_fichier_a_rappeler_n_est_jamais_lu(uint recall)
    {
        var attributes = Archive | Reparse | recall;
        Assert.Equal(new EntryTraits(IsLink: false, IsCloudOnly: true), EntryClassifier.Classify(attributes, 0x9000_601A));
        Assert.False(EntryClassifier.IsContentReadable(attributes, 0x9000_601A));

        // Même sans tag reconnu (autre service de stockage).
        Assert.True(EntryClassifier.Classify(Archive | recall, 0).IsCloudOnly);
        Assert.False(EntryClassifier.IsContentReadable(Archive | recall, 0));
    }

    [Fact]
    public void Seul_un_dossier_non_rempli_est_considere_en_ligne()
    {
        const uint tag = 0x9000_601A;
        Assert.True(EntryClassifier.Classify(Directory | Reparse | RecallOnOpen, tag).IsCloudOnly);
        Assert.False(EntryClassifier.Classify(Directory | Reparse | RecallOnDataAccess, tag).IsCloudOnly);
        Assert.False(EntryClassifier.Classify(Directory | Reparse | Offline, tag).IsCloudOnly);
    }

    [Theory]
    [InlineData(0x8000_0017)] // WOF : fichier système compressé
    [InlineData(0x8000_0013)] // déduplication
    [InlineData(0x8000_001B)] // alias du Microsoft Store
    [InlineData(0x8000_0023)] // socket Unix
    public void Les_autres_tags_ne_sont_ni_des_liens_ni_des_fichiers_en_ligne(uint tag)
    {
        Assert.False(EntryClassifier.IsCloudTag(tag));
        Assert.Equal(default, EntryClassifier.Classify(Archive | Reparse, tag));

        // Le contenu brut n'est pas le contenu réel : ne pas le comparer.
        Assert.False(EntryClassifier.IsContentReadable(Archive | Reparse, tag));
    }

    [Fact]
    public void Sans_attribut_reparse_le_champ_du_tag_est_ignore()
    {
        // Le champ contient alors la taille des attributs étendus.
        Assert.Equal(default, EntryClassifier.Classify(Archive, 0xA000_0003));
        Assert.True(EntryClassifier.IsContentReadable(Archive, 0xA000_0003));
    }

    [Fact]
    public void Un_dossier_n_a_pas_de_contenu_lisible() => Assert.False(EntryClassifier.IsContentReadable(Directory, 0));
}
