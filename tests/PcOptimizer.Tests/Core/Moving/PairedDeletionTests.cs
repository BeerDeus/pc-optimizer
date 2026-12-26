using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Tests.Core.Moving;

public sealed class PairedDeletionTests : IDisposable
{
    private const string Victim = @"C:\Données\a.txt";
    private const string Twin = @"D:\Perso\a.txt";

    private readonly PortableDisk _disk = new();
    private readonly PortableMoveFileSystem _files;

    public PairedDeletionTests()
    {
        _files = new(_disk, new FaultInjector());
        _disk.AddFile(Victim, "précieux");
    }

    public void Dispose() => _disk.Dispose();

    [Fact]
    public void Jumeau_identique_supprime_la_victime_seule()
    {
        _disk.AddFile(Twin, "précieux");
        Assert.Equal(DeletionResult.Deleted, Delete().Result);
        Assert.False(_disk.Exists(Victim));
        Assert.Equal("précieux", _disk.ReadText(Twin));
        Assert.Equal(DeletionResult.AlreadyGone, Delete().Result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("precieux!")]
    [InlineData("précieuX")]
    [InlineData("")]
    public void Jumeau_absent_ou_different_conserve(string? twin)
    {
        if (twin is not null)
        {
            _disk.AddFile(Twin, twin);
        }

        AssertKept(Delete());
    }

    [Fact]
    public void Empreinte_differente_du_manifeste_conserve()
    {
        _disk.AddFile(Twin, "précieux");
        AssertKept(Delete(new FileFingerprint(9, new string('0', 64))));
    }

    [Fact]
    public void Un_fichier_n_est_jamais_son_propre_jumeau()
    {
        // « D:\Perso » est un lien vers le dossier d'origine : les deux chemins mènent au même fichier.
        _disk.AddLink(@"D:\Perso", @"C:\Données");
        AssertKept(Delete());
        AssertKept(PairedDeletion.Delete(_files, _ => GuardVerdict.Allow, Victim, Victim.ToUpperInvariant(), null, null, default));
    }

    [Fact]
    public void Parent_remplace_par_un_lien_conserve()
    {
        _disk.AddFile(@"C:\Ailleurs\a.txt", "précieux");
        _disk.AddFile(Twin, "précieux");
        _disk.AddLink(@"C:\Raccourci", @"C:\Ailleurs");
        Assert.Equal(
            DeletionResult.Kept,
            PairedDeletion.Delete(_files, _ => GuardVerdict.Allow, @"C:\Raccourci\a.txt", Twin, null, null, default).Result);
        Assert.True(_disk.Exists(@"C:\Ailleurs\a.txt"));
    }

    [Fact]
    public void Liste_noire_consultee_sur_le_chemin_reel()
    {
        _disk.AddFile(Twin, "précieux");
        var seen = new List<string>();
        AssertKept(PairedDeletion.Delete(
            _files,
            path =>
            {
                seen.Add(path);
                return new(GuardReason.SystemFolder, "Interdit.");
            },
            Victim, Twin, null, null, default));
        Assert.Equal([Victim], seen);
    }

    [Fact]
    public void Flux_alternatifs_compares_dans_le_bon_sens()
    {
        var plain = new FileFingerprint(1, "AA");
        var withStream = new FileFingerprint(1, "aa", new Dictionary<string, string> { [":Zone.Identifier"] = "01" });
        var otherStream = new FileFingerprint(1, "aa", new Dictionary<string, string> { [":zone.identifier"] = "02" });
        Assert.True(withStream.Covers(plain));
        Assert.False(plain.Covers(withStream));
        Assert.False(withStream.Covers(otherStream));
        Assert.False(plain.Matches(withStream));
        Assert.True(withStream.Matches(new(1, "AA", new Dictionary<string, string> { [":ZONE.Identifier"] = "01" })));
        Assert.False(plain.Covers(new(2, "aa")));
    }

    private DeletionOutcome Delete(FileFingerprint? expected = null) =>
        PairedDeletion.Delete(_files, _ => GuardVerdict.Allow, Victim, Twin, expected, null, default);

    private void AssertKept(DeletionOutcome outcome)
    {
        Assert.Equal(DeletionResult.Kept, outcome.Result);
        Assert.NotNull(outcome.Reason);
        Assert.Equal("précieux", _disk.ReadText(Victim));
    }
}
