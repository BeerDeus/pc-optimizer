using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

public class DiskScannerTests
{
    private const long Mo = 1024 * 1024;

    [Fact]
    public async Task Additionne_les_tailles_et_trie_les_dossiers()
    {
        var disk = new FakeDisk()
            .File(@"C:\racine.bin", 1)
            .File(@"C:\Été\à côté.txt", 10)
            .File(@"C:\Été\photos\a.jpg", 100)
            .File(@"C:\Été\photos\b.jpg", 200)
            .File(@"C:\Musique\c.flac", 1000)
            .Folder(@"C:\vide");

        var result = await Scan(disk);

        Assert.Equal((1311, 5), (result.TotalSizeOnDisk, result.TotalFiles));
        Assert.Equal(1, result.Root.OwnFilesSize);
        Assert.Equal(["Musique", "Été", "vide"], result.Root.Children.Select(c => c.Name));
        var summer = result.Root.Children[1];
        Assert.Equal((310, 10, 3), (summer.SizeOnDisk, summer.OwnFilesSize, summer.FileCount));
        Assert.Equal(@"C:\Été\photos", summer.Children[0].FullPath);
        Assert.Equal((0, 0), (result.DeniedFolders, result.UnreadableFolders));
    }

    [Fact]
    public async Task Un_sous_dossier_peut_etre_analyse_seul()
    {
        var disk = new FakeDisk().File(@"C:\a\b\x", 7).File(@"C:\autre", 1000);
        var result = await Scan(disk, @"C:\a");
        Assert.Equal(7, result.TotalSizeOnDisk);
        Assert.Equal(@"C:\a\b", result.Root.Children[0].FullPath);
    }

    [Fact]
    public async Task Les_liens_ne_sont_jamais_suivis_meme_en_boucle()
    {
        var disk = new FakeDisk().File(@"C:\a\x", 5).Link(@"C:\a\boucle", @"C:\a").Link(@"C:\vers a", @"C:\a");
        var result = await Scan(disk);
        Assert.Equal((5, 1), (result.TotalSizeOnDisk, result.TotalFiles));
        Assert.Equal([@"C:\", @"C:\a"], disk.Listed.Order());
    }

    [Fact]
    public async Task Un_hardlink_est_compte_une_seule_fois_toujours_au_meme_endroit()
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var disk = new FakeDisk();
            for (var i = 0; i < 40; i++)
            {
                // Le premier dossier alphabétique est, une fois sur deux, le plus profond.
                disk.File($@"C:\z{i:00}\x", 2 * Mo, id: 7).File($@"C:\m\n\{i:00}\y", 3 * Mo, id: (ulong)(100 + (i % 3)));
            }

            disk.File(@"C:\a\profond\tres\x", 2 * Mo, id: 7);
            var result = await Scan(disk, workers: 8);

            Assert.Equal((2 + 9) * Mo, result.TotalSizeOnDisk);
            Assert.Equal(81, result.TotalFiles);
            Assert.Equal((40 * 2 * Mo) + (37 * 3 * Mo), result.HardlinkSavedBytes);
            Assert.Equal(2 * Mo, result.Root.Children.Single(c => c.Name == "a").SizeOnDisk);
            Assert.All(result.Root.Children.Where(c => c.Name[0] == 'z'), c => Assert.Equal(0, c.SizeOnDisk));
            var shared = result.Root.Children.Single(c => c.Name == "m").Children[0];
            Assert.All(["00", "01", "02"], n => Assert.Equal(3 * Mo, shared.Children.Single(c => c.Name == n).SizeOnDisk));
            Assert.Equal(
                [@"C:\m\n\00\y", @"C:\m\n\01\y", @"C:\m\n\02\y", @"C:\a\profond\tres\x"], result.Files.Select(f => f.Path));
        }
    }

    [Fact]
    public async Task Sans_identifiant_chaque_fichier_est_compte()
    {
        var result = await Scan(new FakeDisk().File(@"C:\a", 5).File(@"C:\b", 5));
        Assert.Equal((10, 0), (result.TotalSizeOnDisk, result.HardlinkSavedBytes));
    }

    [Fact]
    public async Task Les_elements_en_ligne_n_occupent_rien_et_ne_sont_pas_listes()
    {
        var disk = new FakeDisk()
            .File(@"C:\OneDrive\film.mkv", 0, id: 1, logical: 500 * Mo, cloud: true)
            .File(@"C:\OneDrive\partiel.zip", 2 * Mo, id: 2, logical: 10 * Mo, cloud: true)
            .CloudFolder(@"C:\OneDrive\jamais ouvert");

        var result = await Scan(disk);

        Assert.Equal(2 * Mo, result.TotalSizeOnDisk);
        Assert.Equal(508 * Mo, result.CloudOnlyLogicalBytes);
        Assert.Equal(2, result.Files.Count);
        Assert.All(result.Files, f => Assert.True(f.IsCloudOnly));
        Assert.Contains(result.Root.Children[0].Children, c => c.Name == "jamais ouvert");
    }

    [Fact]
    public async Task Refus_erreurs_et_disparitions_sont_distingues()
    {
        var disk = new FakeDisk()
            .File(@"C:\ok\x", 5)
            .Fail(@"C:\refusé", new UnauthorizedAccessException())
            .Fail(@"C:\abîmé", new IOException("secteur illisible"))
            .Fail(@"C:\disparu", new FileNotFoundException())
            .Fail(@"C:\disparu aussi", new DirectoryNotFoundException());

        var result = await Scan(disk);

        Assert.Equal((5, 1, 1), (result.TotalSizeOnDisk, result.DeniedFolders, result.UnreadableFolders));
        Assert.Equal("refusé", Assert.Single(result.Root.Children, c => c.AccessDenied).Name);
    }

    [Fact]
    public async Task Un_dossier_de_depart_refuse_est_une_erreur() =>
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Scan(new FakeDisk().Fail(@"C:\privé", new UnauthorizedAccessException()), @"C:\privé"));

    [Fact]
    public async Task Une_erreur_inattendue_arrete_l_analyse_au_lieu_de_la_bloquer()
    {
        var disk = new FakeDisk().Fail(@"C:\a", new InvalidOperationException("défaut")).File(@"C:\b\c\d\x", 1);
        var scan = Scan(disk, workers: 4);
        Assert.Same(scan, await Task.WhenAny(scan, Task.Delay(TimeSpan.FromSeconds(30))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scan);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"\\serveur\partage")]
    [InlineData(@"C:\a\..\b")]
    public async Task Un_depart_invalide_est_refuse(string root) =>
        await Assert.ThrowsAsync<ArgumentException>(() => Scan(new FakeDisk(), root));

    [Fact]
    public async Task L_annulation_n_attend_pas_un_disque_bloque()
    {
        using var release = new ManualResetEventSlim();
        using var blocked = new CountdownEvent(4);
        var disk = new FakeDisk().File(@"C:\1\x", 1).File(@"C:\2\x", 1).File(@"C:\3\x", 1).File(@"C:\4\x", 1);
        disk.OnList = path =>
        {
            if (path != @"C:\")
            {
                blocked.Signal();
                release.Wait();
            }
        };
        using var cancellation = new CancellationTokenSource();
        var scan = new DiskScanner(disk, 4).ScanAsync(new() { Root = @"C:\" }, null, cancellation.Token);
        Assert.True(blocked.Wait(TimeSpan.FromSeconds(30)));

        var watch = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);

        // Objectif réel : moins de 200 ms. La marge couvre une machine de CI surchargée ; attendre le disque ne finirait jamais.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.ElapsedMilliseconds} ms");
        release.Set();
    }

    [Fact]
    public async Task Une_annulation_prealable_ne_lit_rien()
    {
        var disk = new FakeDisk();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new DiskScanner(disk).ScanAsync(new() { Root = @"C:\" }, null, new CancellationToken(canceled: true)));
        Assert.Empty(disk.Listed);
    }

    [Fact]
    public async Task La_progression_est_reelle_croissante_et_limitee()
    {
        var disk = new FakeDisk { OnList = _ => Thread.Sleep(5) };
        for (var i = 0; i < 100; i++)
        {
            disk.File($@"C:\{i:000}\x", 10);
        }

        var progress = new ProgressRecorder<ScanProgress>();
        var watch = Stopwatch.StartNew();
        await new DiskScanner(disk, 1).ScanAsync(new() { Root = @"C:\", VolumeUsedBytes = 2000 }, progress, CancellationToken.None);

        var steps = progress.Values;
        Assert.InRange(steps.Count, 2, (watch.ElapsedMilliseconds / 100) + 2);
        Assert.All(steps.SkipLast(1), s =>
        {
            Assert.Equal(s.BytesSeen / 2000.0, s.Fraction);
            Assert.StartsWith(@"C:\", s.CurrentFolder);
        });
        Assert.Equal(steps.Select(s => s.Fraction).Order(), steps.Select(s => s.Fraction));
        Assert.Equal(new ScanProgress(1, 100, 1000, null), steps[^1]);
    }

    [Fact]
    public async Task Sans_espace_occupe_connu_la_progression_reste_inconnue()
    {
        var progress = new ProgressRecorder<ScanProgress>();
        await new DiskScanner(new FakeDisk().File(@"C:\a", 1)).ScanAsync(new() { Root = @"C:\" }, progress, CancellationToken.None);
        Assert.All(progress.Values, p => Assert.Null(p.Fraction));
    }

    [Fact]
    public async Task Un_volume_plus_plein_que_prevu_ne_depasse_pas_100_pour_cent()
    {
        var disk = new FakeDisk { OnList = _ => Thread.Sleep(120) }.File(@"C:\a\x", 5000).File(@"C:\b\x", 5000);
        var progress = new ProgressRecorder<ScanProgress>();
        await new DiskScanner(disk, 1).ScanAsync(new() { Root = @"C:\", VolumeUsedBytes = 10 }, progress, CancellationToken.None);
        Assert.All(progress.Values, p => Assert.InRange(p.Fraction!.Value, 0, 1));
    }

    [Fact]
    public async Task Une_profondeur_de_5000_niveaux_est_acceptee()
    {
        var result = await new DiskScanner(new DeepDisk(5000)).ScanAsync(new() { Root = @"C:\" }, null, CancellationToken.None);

        Assert.Equal((5000, 5000), (result.TotalFiles, result.TotalSizeOnDisk));
        var node = result.Root;
        var depth = 0;
        for (; node.Children.Count > 0; node = node.Children[0])
        {
            depth++;
        }

        Assert.Equal(5000, depth);
        Assert.Equal(2 + (5000 * 2), node.FullPath.Length);
    }

    [Fact]
    public async Task Cent_mille_entrees_sont_traitees_vite()
    {
        const int folders = 1000;
        const int files = 100;
        var disk = new FakeDisk();
        for (var folder = 0; folder < folders; folder++)
        {
            for (var file = 0; file < files; file++)
            {
                disk.File($@"C:\{folder % 10}\{folder}\f{file}", 4096, id: (ulong)((folder * files) + file + 1));
            }
        }

        var result = await Scan(disk);

        Assert.Equal((folders * files, folders * files * 4096L), (result.TotalFiles, result.TotalSizeOnDisk));

        // Très large, pour une machine de CI chargée : quelques dizaines de millisecondes en temps normal.
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(10), result.Elapsed.ToString());
    }

    [Fact]
    public async Task L_ecart_avec_l_espace_occupe_est_annonce()
    {
        var disk = new FakeDisk().File(@"C:\a", 100 * Mo).Fail(@"C:\x", new UnauthorizedAccessException());
        var result = await Scan(disk);
        Assert.Null(ScanTexts.DescribeGap(result));

        var text = ScanTexts.DescribeGap(result with { VolumeUsedBytes = 150 * Mo })!;
        Assert.StartsWith("50\u00A0Mo occupés ne sont pas détaillés ici. 1 dossier sans autorisation de lecture.", text);
        Assert.Contains("dépasse de 50\u00A0Mo", ScanTexts.DescribeGap(result with { VolumeUsedBytes = 50 * Mo }));
        Assert.Contains(
            "3 dossiers illisibles.", ScanTexts.DescribeGap(result with { VolumeUsedBytes = 150 * Mo, UnreadableFolders = 3 }));
    }

    private static Task<ScanResult> Scan(FakeDisk disk, string root = @"C:\", int workers = 4) =>
        new DiskScanner(disk, workers).ScanAsync(new() { Root = root }, null, CancellationToken.None);

    /// <summary>Chaque dossier contient un fichier et un seul sous-dossier.</summary>
    private sealed class DeepDisk(int depth) : IDirectoryEnumerator
    {
        public IReadOnlyList<RawEntry> List(string directory)
        {
            var level = directory.Length == 3 ? 0 : (directory.Length - 2) / 2;
            return level == depth
                ? []
                : [new() { Name = "d", IsDirectory = true }, new() { Name = "f", IsDirectory = false, SizeOnDisk = 1, LogicalSize = 1 }];
        }
    }
}
