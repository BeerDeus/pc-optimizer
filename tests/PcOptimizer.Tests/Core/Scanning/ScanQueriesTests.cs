using PcOptimizer.Core.Scanning;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Scanning;

public class ScanQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ScanQueries _queries = new(new FileAdvisor(new FakeLocations()));

    [Fact]
    public async Task Un_parent_ne_repete_pas_son_unique_gros_enfant()
    {
        var root = await Scan(new FakeDisk()
            .File(@"C:\a\b\c\gros.bin", 1000)
            .File(@"C:\a\petit.txt", 50)
            .File(@"C:\d\x\1", 300)
            .File(@"C:\d\y\2", 300));

        // a (1050) et b (1000) sont expliqués par c ; d apprend quelque chose, car il se partage entre x et y.
        Assert.Equal([@"C:\a\b\c", @"C:\d", @"C:\d\x", @"C:\d\y"], Folders(root, 10));
        Assert.Equal([@"C:\a\b\c", @"C:\d"], Folders(root, 2));
        Assert.Empty(Folders(root, 0));
    }

    [Fact]
    public async Task Le_seuil_de_90_pour_cent_est_applique()
    {
        var root = await Scan(new FakeDisk()
            .File(@"C:\a\b\x", 90).File(@"C:\a\y", 10)
            .File(@"C:\c\d\x", 89).File(@"C:\c\y", 11));
        Assert.Equal([@"C:\c", @"C:\a\b", @"C:\c\d"], Folders(root, 10));
    }

    [Fact]
    public async Task Les_dossiers_vides_ne_sont_pas_listes() =>
        Assert.Empty(Folders(await Scan(new FakeDisk().Folder(@"C:\a\b")), 10));

    [Fact]
    public async Task Les_dossiers_de_Windows_sont_signales_ou_masques()
    {
        var root = await Scan(new FakeDisk()
            .File(@"C:\Windows\System32\a.dll", 500).File(@"C:\Windows\b", 500)
            .File(@"C:\Program Files\Jeu\c", 400).File(@"C:\Users\Zoé\Vidéos\d", 300));

        var all = _queries.LargestFolders(root, 10);
        Assert.Equal(@"C:\Windows", all[0].Path);
        Assert.True(all[0].Advice.IsSystemItem);
        Assert.Equal([@"C:\Program Files\Jeu", @"C:\Users\Zoé\Vidéos"], _queries.LargestFolders(root, 10, false).Select(f => f.Path));
    }

    [Fact]
    public void Les_gros_fichiers_excluent_ceux_qui_n_occupent_rien()
    {
        ScannedFile[] files =
        [
            File(@"C:\Users\Zoé\a", 10), File(@"C:\hiberfil.sys", 100), File(@"C:\Users\Zoé\b", 50),
            File(@"C:\Users\Zoé\OneDrive\c", 0) with { LogicalSize = 9999, IsCloudOnly = true },
        ];
        Assert.Equal([@"C:\hiberfil.sys", @"C:\Users\Zoé\b"], _queries.LargestFiles(files, 2).Select(f => f.File.Path));
        Assert.Equal([@"C:\Users\Zoé\b", @"C:\Users\Zoé\a"], _queries.LargestFiles(files, 9, false).Select(f => f.File.Path));
    }

    [Fact]
    public void Les_fichiers_anciens_se_basent_sur_la_derniere_modification()
    {
        ScannedFile[] files =
        [
            File(@"C:\d\récent", 100, Now.AddDays(-364)),
            File(@"C:\d\limite", 10, Now.AddDays(-365)),
            File(@"C:\d\ancien", 50, Now.AddYears(-8)),
            File(@"C:\d\date inconnue", 70, default(DateTimeOffset)),
            File(@"C:\Windows\vieux.dll", 900, Now.AddYears(-8)),
        ];
        var old = _queries.OldFiles(files, ScanQueries.DefaultOldAge, Now, 10);
        Assert.Equal([@"C:\d\ancien", @"C:\d\limite"], old.Select(f => f.File.Path));
        Assert.Contains("dernière modification", ScanTexts.OldFilesHelp);
    }

    private List<string> Folders(FolderNode root, int count) => [.. _queries.LargestFolders(root, count).Select(f => f.Path)];

    private static ScannedFile File(string path, long size, DateTimeOffset? date = null) => new(path, size, size, date ?? Now, 0, false);

    private static async Task<FolderNode> Scan(FakeDisk disk) =>
        (await new DiskScanner(disk).ScanAsync(new() { Root = @"C:\" }, null, CancellationToken.None)).Root;
}
