using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

public class DuplicateFinderTests
{
    private const int Large = 300_000;

    [Fact]
    public async Task Trouve_les_copies_exactes_et_calcule_leur_empreinte()
    {
        var content = Content(Large);
        var disk = new FakeFiles().Add(@"C:\b\été.jpg", content).Add(@"C:\a\copie.jpg", content).Add(@"C:\autre", Content(Large, seed: 2));

        var group = Assert.Single(await Find(disk));

        Assert.Equal([@"C:\a\copie.jpg", @"C:\b\été.jpg"], group.Files.Select(f => f.Path));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), group.Sha256);
        Assert.Equal((Large, Large), (group.FileSize, group.WastedBytes));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(DuplicateFinder.EdgeBytes)]
    [InlineData((2 * DuplicateFinder.EdgeBytes) - 1)]
    [InlineData((2 * DuplicateFinder.EdgeBytes) + 1)]
    [InlineData(2_500_000)]
    public async Task Toutes_les_tailles_sont_comparees_correctement(int size)
    {
        var content = Content(size);
        var different = (byte[])content.Clone();
        different[size / 2] ^= 1;
        var disk = new FakeFiles().Add(@"C:\1", content).Add(@"C:\2", content).Add(@"C:\3", different);
        Assert.Equal([@"C:\1", @"C:\2"], Assert.Single(await Find(disk)).Files.Select(f => f.Path));
    }

    [Fact]
    public async Task Une_difference_au_milieu_n_est_vue_que_par_l_empreinte_complete()
    {
        var content = Content(Large);
        var different = (byte[])content.Clone();
        different[Large / 2] ^= 1;
        var disk = new FakeFiles().Add(@"C:\1", content).Add(@"C:\2", different);
        Assert.Empty(await Find(disk));
        Assert.Equal(2 * (Large + (2 * DuplicateFinder.EdgeBytes)), disk.BytesRead);
    }

    [Fact]
    public async Task Une_difference_au_debut_evite_de_tout_lire()
    {
        var disk = new FakeFiles().Add(@"C:\1", Content(Large)).Add(@"C:\2", Content(Large, seed: 2));
        Assert.Empty(await Find(disk));
        Assert.Equal(4 * DuplicateFinder.EdgeBytes, disk.BytesRead);
    }

    [Fact]
    public async Task Les_fichiers_a_ignorer_ne_sont_jamais_ouverts()
    {
        var content = Content(5000);
        var disk = new FakeFiles()
            .Add(@"C:\OneDrive\1", content).Add(@"C:\OneDrive\2", content)
            .Add(@"C:\vide1", []).Add(@"C:\vide2", [])
            .Add(@"C:\lien1", content, id: 9).Add(@"C:\lien2", content, id: 9)
            .Add(@"C:\Windows\x", content)
            .Add(@"C:\taille unique", Content(77));
        var files = disk.Files.Select(f => f.Path.Contains("OneDrive") ? f with { IsCloudOnly = true } : f).ToList();

        var finder = new DuplicateFinder(disk, disk, path => path.StartsWith(@"C:\Windows"));
        Assert.Empty(await finder.FindAsync(files, null, CancellationToken.None));
        Assert.Empty(disk.Opened);
    }

    [Fact]
    public async Task Un_hardlink_inconnu_de_l_analyse_est_reconnu_a_la_lecture()
    {
        var content = Content(5000);
        var disk = new FakeFiles().Add(@"C:\1", content, id: 9).Add(@"C:\2", content, id: 9);
        var files = disk.Files.Select(f => f with { FileId = 0 }).ToList();
        Assert.Empty(await new DuplicateFinder(disk, disk, _ => false).FindAsync(files, null, CancellationToken.None));
    }

    [Fact]
    public async Task Le_meme_chemin_donne_deux_fois_n_est_pas_un_doublon()
    {
        var disk = new FakeFiles().Add(@"C:\1", Content(5000));
        var file = disk.Files.Single();
        Assert.Empty(await new DuplicateFinder(disk, disk, _ => false).FindAsync(
            [file, file with { Path = @"c:\1" }], null, CancellationToken.None));
    }

    [Fact]
    public async Task Un_fichier_illisible_n_empeche_pas_les_autres()
    {
        var content = Content(Large);
        var disk = new FakeFiles().Add(@"C:\1", content).Add(@"C:\2", content).Add(@"C:\3", content).Add(@"C:\4", content).Add(@"C:\5", content);
        disk.OnOpen = path =>
        {
            switch (path)
            {
                case @"C:\1": throw new IOException("verrouillé");
                case @"C:\2": throw new UnauthorizedAccessException();
                case @"C:\3": throw new FileNotFoundException();
            }
        };
        var progress = new ProgressRecorder<OperationProgress>();
        Assert.Equal([@"C:\4", @"C:\5"], Assert.Single(await Find(disk, progress)).Files.Select(f => f.Path));
        Assert.StartsWith("3 fichiers ignorés", progress.Values[^1].Detail);
    }

    [Fact]
    public async Task Un_fichier_change_depuis_l_analyse_est_ignore()
    {
        var content = Content(5000);
        var disk = new FakeFiles().Add(@"C:\1", content).Add(@"C:\2", content);
        var files = disk.Files.ToList();
        disk.Add(@"C:\2", Content(6000));
        Assert.Empty(await new DuplicateFinder(disk, disk, _ => false).FindAsync(files, null, CancellationToken.None));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("remplacement")]
    [InlineData("raccourci")]
    [InlineData("suppression")]
    public async Task Un_fichier_modifie_pendant_la_lecture_n_est_jamais_declare_identique(string change)
    {
        var content = Content(Large);
        var disk = new FakeFiles().Add(@"C:\1", content, id: 1).Add(@"C:\2", content, id: 2);
        var opened = 0;
        disk.OnOpen = path =>
        {
            // Au second passage seulement : la comparaison rapide a déjà réussi.
            if (path != @"C:\2" || ++opened != 2)
            {
                return;
            }

            switch (change)
            {
                case "date": disk.Add(path, content, id: 2, date: FakeDisk.Date.AddSeconds(1)); break;
                case "remplacement": disk.Add(path, content, id: 3); break;
                case "raccourci": disk.Add(path, content[..100], id: 2); break;
                case "suppression": disk.Remove(path); break;
            }
        };
        Assert.Empty(await Find(disk));
    }

    [Fact]
    public async Task La_progression_avance_toujours_et_finit_a_100_pour_cent()
    {
        var disk = new FakeFiles { OnRead = () => Thread.Sleep(15) };
        for (var i = 0; i < 12; i++)
        {
            disk.Add($@"C:\{i}", Content(Large, seed: i / 2));
        }

        var progress = new ProgressRecorder<OperationProgress>();
        Assert.Equal(6, (await Find(disk, progress)).Count);

        var fractions = progress.Values.Select(p => p.Fraction!.Value).ToList();
        Assert.True(fractions.Count > 2);
        Assert.Equal(fractions.Order(), fractions);
        Assert.All(fractions, f => Assert.InRange(f, 0, 1));
        Assert.Equal(new OperationProgress(1, "Recherche des doublons terminée"), progress.Values[^1]);
    }

    [Fact]
    public async Task L_annulation_n_attend_pas_une_lecture_bloquee()
    {
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var disk = new FakeFiles().Add(@"C:\1", Content(5000)).Add(@"C:\2", Content(5000));
        disk.OnRead = () =>
        {
            reading.Set();
            release.Wait();
        };
        using var cancellation = new CancellationTokenSource();
        var search = new DuplicateFinder(disk, disk, _ => false).FindAsync(disk.Files, null, cancellation.Token);
        Assert.True(reading.Wait(TimeSpan.FromSeconds(30)));

        var watch = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.ElapsedMilliseconds} ms");
        release.Set();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(16, 2)]
    public async Task Le_nombre_de_lectures_simultanees_est_limite(int requested, int maximum)
    {
        var content = Content(Large);
        var current = 0;
        var peak = 0;
        var disk = new FakeFiles();
        disk.OnRead = () =>
        {
            var value = Interlocked.Increment(ref current);
            lock (disk)
            {
                peak = Math.Max(peak, value);
            }

            Thread.Sleep(2);
            Interlocked.Decrement(ref current);
        };
        for (var i = 0; i < 8; i++)
        {
            disk.Add($@"C:\{i}", content);
        }

        await new DuplicateFinder(disk, disk, _ => false, requested).FindAsync(disk.Files, null, CancellationToken.None);
        Assert.InRange(peak, 1, maximum);
    }

    [Fact]
    public async Task Les_groupes_sont_tries_par_place_perdue()
    {
        var disk = new FakeFiles();
        for (var i = 0; i < 5; i++)
        {
            disk.Add($@"C:\petit{i}", Content(3000));
        }

        disk.Add(@"C:\grand1", Content(10_000)).Add(@"C:\grand2", Content(10_000));
        Assert.Equal([12_000, 10_000], (await Find(disk)).Select(g => g.WastedBytes));
    }

    private static Task<IReadOnlyList<DuplicateGroup>> Find(FakeFiles disk, IProgress<OperationProgress>? progress = null) =>
        new DuplicateFinder(disk, disk, _ => false).FindAsync(disk.Files, progress, CancellationToken.None);

    private static byte[] Content(int size, int seed = 1)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Fichiers fictifs en mémoire.</summary>
    private sealed class FakeFiles : ISafeFileReader, IFileStampReader
    {
        private readonly SortedDictionary<string, (byte[] Content, FileStamp Stamp)> _files = new(StringComparer.Ordinal);
        private readonly List<string> _opened = [];
        private long _bytesRead;

        public Action<string>? OnOpen { get; set; }

        public Action? OnRead { get; set; }

        public IReadOnlyList<string> Opened => _opened;

        public long BytesRead => _bytesRead;

        public IReadOnlyList<ScannedFile> Files =>
            [.. _files.Select(f => new ScannedFile(
                f.Key, f.Value.Content.Length, f.Value.Content.Length, f.Value.Stamp.LastWrite, f.Value.Stamp.FileId, false))];

        public FakeFiles Add(string path, byte[] content, ulong id = 0, DateTimeOffset? date = null)
        {
            lock (_files)
            {
                _files[path] = (content, new(content.Length, date ?? FakeDisk.Date, id));
            }

            return this;
        }

        public void Remove(string path)
        {
            lock (_files)
            {
                _files.Remove(path);
            }
        }

        public Stream OpenRead(string path)
        {
            lock (_files)
            {
                _opened.Add(path);
                var content = _files[path].Content;
                OnOpen?.Invoke(path);
                return new CountingStream(content, this);
            }
        }

        public FileStamp? ReadStamp(string path)
        {
            lock (_files)
            {
                return _files.TryGetValue(path, out var file) ? file.Stamp : null;
            }
        }

        private sealed class CountingStream(byte[] content, FakeFiles owner) : MemoryStream(content, writable: false)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                owner.OnRead?.Invoke();
                var read = base.Read(buffer, offset, count);
                Interlocked.Add(ref owner._bytesRead, read);
                return read;
            }
        }
    }
}
