using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

public class MoveSimulationTests
{
    [Theory]
    [InlineData("dossier connu")]
    [InlineData("dossier")]
    [InlineData("dossier avec lien")]
    [InlineData("fichier")]
    public async Task Ne_modifie_rien_et_decrit_tout(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var before = bench.Disk.AllFiles();
        var session = bench.Start();
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        Assert.Empty(simulation.Recap.Blockers);
        // Seul avertissement permis : hors du profil, les fichiers ne sont plus fermés aux autres comptes.
        Assert.All(simulation.Recap.Warnings, w => Assert.Contains("autres comptes", w, StringComparison.Ordinal));
        Assert.Equal(bench.Source.Contains(@"\Users\", StringComparison.Ordinal) ? 1 : 0, simulation.Recap.Warnings.Count);
        Assert.Equal(Reversibility.Reversible, simulation.Recap.Reversibility);
        Assert.Equal(0, session.Faults.Count);
        Assert.Equal(before, bench.Disk.AllFiles());
        Assert.False(Directory.Exists(bench.Disk.JournalDirectory));
        Assert.Equal(bench.Destination, simulation.Plan.DestinationPath);
        Assert.Equal(bench.Originals.Count, simulation.Plan.Files.Count);
        Assert.Contains(simulation.Recap.Lines, l => l.Label == "Durée" && l.Value.StartsWith("Inconnue", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Users\Zoé\AppData\Local\Jeu")]
    [InlineData(@"C:\")]
    [InlineData(@"\\serveur\partage")]
    public Task Liste_noire_sur_la_source(string source) => AssertBlockedAsync(bench => bench.Request with { SourcePath = source });

    [Theory]
    [InlineData(@"D:\Windows")]
    [InlineData(@"D:\Absent")]
    [InlineData(@"C:\Données\Projets été")]
    [InlineData(@"C:\Données\Projets été\Sous")]
    [InlineData(@"C:\Données")]
    public Task Destination_refusee(string destination) =>
        AssertBlockedAsync(bench => bench.Request with { DestinationDirectory = destination });

    [Fact]
    public Task Meme_disque_refuse() => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.AddFolder(@"C:\Ailleurs");
            return bench.Request with { DestinationDirectory = @"C:\Ailleurs" };
        },
        "aucun espace");

    [Fact]
    public async Task Racine_de_disque_acceptee_comme_dossier_d_accueil()
    {
        using var bench = MoveBench.Create("dossier");
        var simulation = await bench.Start().Service.SimulateAsync(bench.Request with { DestinationDirectory = @"D:\" }, null, default);
        Assert.Empty(simulation.Recap.Blockers);
        Assert.Equal(@"D:\Projets été", simulation.Plan.DestinationPath);
    }

    [Fact]
    public async Task Destination_existante_devient_nom_2_sans_fusion()
    {
        using var bench = MoveBench.Create("dossier");
        bench.Stranger(MoveBench.Target + @"\PROJETS ÉTÉ\Sous\rapport.txt", "un autre rapport");
        var session = bench.Start();
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("Projets été (2)", StringComparison.Ordinal));
        bench.Destination += " (2)";
        Assert.Equal(bench.Destination, simulation.Plan.DestinationPath);
        await session.Service.ExecuteAsync(simulation.Confirm(), null, default);
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertCompleted();
    }

    [Fact]
    public Task OneDrive_source() => AssertBlockedAsync(
        bench =>
        {
            bench.OneDrive.Root = @"C:\Données";
            return bench.Request;
        },
        "OneDrive");

    [Fact]
    public Task OneDrive_dans_la_source() => AssertBlockedAsync(
        bench =>
        {
            bench.OneDrive.Root = bench.Source + @"\Sous";
            return bench.Request;
        },
        "OneDrive");

    [Fact]
    public Task OneDrive_destination() => AssertBlockedAsync(
        bench =>
        {
            bench.OneDrive.Root = MoveBench.Target;
            return bench.Request;
        },
        "OneDrive");

    [Theory]
    [InlineData(true, false, false, "en ligne")]
    [InlineData(false, true, false, "chiffré")]
    [InlineData(false, false, true, "particulier")]
    public Task Fichiers_non_copiables(bool cloud, bool encrypted, bool special, string reason) => AssertBlockedAsync(
        (bench, session) => session.Files.Overrides[bench.Source + @"\Sous\rapport.txt"] =
            new() { Name = "", IsDirectory = false, IsCloud = cloud, IsEncrypted = encrypted, IsSpecial = special },
        reason);

    [Fact]
    public Task Fichier_verrouille_nomme_avec_son_programme() => AssertBlockedAsync(
        (bench, session) =>
        {
            bench.Users.Programs.Add("Microsoft Word");
            session.Files.Locked.Add(bench.Source + @"\Sous\rapport.txt");
        },
        "Microsoft Word",
        "rapport.txt");

    [Fact]
    public Task Fichier_et_dossier_refuses() => AssertBlockedAsync(
        (bench, session) => session.Files.Denied.Add(bench.Source + @"\Sous\rapport.txt"), "refuse l'accès", "rapport.txt");

    [Fact]
    public Task Dossier_illisible() => AssertBlockedAsync(
        (bench, session) => session.Files.Denied.Add(bench.Source + @"\Sous"), "incomplet", "Sous");

    [Fact]
    public Task Destination_sans_droit_d_ecriture() => AssertBlockedAsync(
        (_, session) => session.Files.Denied.Add(MoveBench.Target), "droit d'écrire");

    [Fact]
    public async Task Hardlinks_annonces()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        session.Files.Accesses[bench.Source + @"\vide.txt"] = new() { LinkCount = 2, AllocatedSize = 0 };
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("séparés", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("dossier", true)]
    [InlineData("dossier avec lien", false)]
    public async Task Liens_dans_la_source(string scenario, bool allowed)
    {
        using var bench = MoveBench.Create(scenario);
        bench.Disk.AddLink(bench.Source + @"\Raccourci", @"C:\Données");
        var simulation = await bench.Start().Service.SimulateAsync(bench.Request, null, default);
        Assert.Equal(allowed, simulation.Recap.CanConfirm);
        Assert.Contains(allowed ? simulation.Recap.Warnings : simulation.Recap.Blockers, w => w.Contains("Raccourci", StringComparison.Ordinal));
        Assert.Equal(["Raccourci"], simulation.Plan.SkippedLinks);
    }

    [Fact]
    public Task La_source_est_un_lien() => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.AddLink(@"C:\Données\Raccourci", bench.Source);
            return bench.Request with { SourcePath = @"C:\Données\Raccourci" };
        },
        "lien");

    [Fact]
    public Task Element_choisi_qui_est_un_dossier_connu() => AssertBlockedAsync(
        bench => bench.Request with { SourcePath = MoveBench.Documents }, "liste des dossiers Windows");

    [Fact]
    public Task Element_choisi_qui_contient_un_dossier_connu() => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.KnownFolders[KnownFolderId.Music] = bench.Source + @"\Sous";
            return bench.Request;
        },
        "Music");

    [Theory]
    [InlineData(MoveBench.Documents + @"\Musique")]
    [InlineData(MoveBench.Documents)]
    [InlineData(@"C:\Users\Zoé")]
    public Task Dossiers_connus_imbriques(string music) => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.AddFolder(music);
            bench.Disk.KnownFolders[KnownFolderId.Music] = music;
            return bench.Request;
        },
        "l'un dans l'autre",
        scenario: "dossier connu");

    [Fact]
    public Task Dossier_connu_deplace_entre_temps() => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.KnownFolders[KnownFolderId.Documents] = @"C:\Autre";
            return bench.Request;
        },
        "Actualisez",
        scenario: "dossier connu");

    [Theory]
    [InlineData(@"C:\Données\Projets été\Sous", GameLauncher.Steam, "Steam")]
    [InlineData(@"C:\Données", GameLauncher.Epic, "Epic")]
    public Task Jeu_detecte(string path, GameLauncher launcher, string expected) => AssertBlockedAsync(
        bench =>
        {
            bench.Games.Games.Add(new(launcher, "Portal", path, null, true));
            return bench.Request;
        },
        expected);

    [Fact]
    public Task Pas_assez_de_place() => AssertBlockedAsync(
        bench =>
        {
            // Quelques octets à copier, mais la marge d'un Go n'y est pas.
            bench.Disk.Volumes['D'] = bench.Disk.Volumes['D'] with { FreeBytes = 1L << 30 };
            return bench.Request;
        },
        "Pas assez de place");

    [Fact]
    public Task Espace_libre_inconnu() => AssertBlockedAsync(
        bench =>
        {
            bench.Disk.Volumes['D'] = bench.Disk.Volumes['D'] with { FreeBytes = null };
            return bench.Request;
        },
        "espace libre");

    [Theory]
    [InlineData("FAT32", VolumeKind.Fixed, "NTFS")]
    [InlineData("exFAT", VolumeKind.Fixed, "NTFS")]
    [InlineData(null, VolumeKind.Fixed, "NTFS")]
    [InlineData("NTFS", VolumeKind.Network, "réseau")]
    [InlineData("UDF", VolumeKind.Optical, "durablement")]
    public Task Volume_cible_inadapte(string? format, VolumeKind kind, string reason) => AssertBlockedAsync(
        bench =>
        {
            bench.Storage.TargetVolume = bench.Storage.TargetVolume with { FileSystem = format, Kind = kind };
            return bench.Request;
        },
        reason);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Disque_defaillant(bool source) => AssertBlockedAsync(
        bench =>
        {
            var failing = new DiskHealth { State = HealthState.Unhealthy };
            if (source)
            {
                bench.Storage.SourceDisk = bench.Storage.SourceDisk with { Health = failing };
            }
            else
            {
                bench.Storage.TargetDisk = bench.Storage.TargetDisk with { Health = failing };
            }

            return bench.Request;
        },
        "panne");

    [Theory]
    [InlineData("dossier", true)]
    [InlineData("dossier connu", false)]
    public async Task Disque_amovible(string scenario, bool allowed)
    {
        using var bench = MoveBench.Create(scenario);
        bench.Storage.TargetDisk = bench.Storage.TargetDisk with { Bus = BusKind.Usb };
        var recap = (await bench.Start().Service.SimulateAsync(bench.Request, null, default)).Recap;
        Assert.Equal(allowed, recap.CanConfirm);
        Assert.Contains(allowed ? recap.Warnings : recap.Blockers, w => w.Contains("débranché", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Avertissements_sur_la_cible()
    {
        using var bench = MoveBench.Create("dossier");
        bench.Storage.SourceVolume = bench.Storage.SourceVolume with { DiskNumbers = [1] };
        bench.Storage.TargetDisk = bench.Storage.TargetDisk with { Media = MediaKind.Hdd, Health = DiskHealth.Unknown };
        var recap = (await bench.Start().Service.SimulateAsync(bench.Request, null, default)).Recap;
        Assert.True(recap.CanConfirm);
        Assert.Contains(recap.Warnings, w => w.Contains("même disque physique", StringComparison.Ordinal) && w.Contains("ne protège pas", StringComparison.Ordinal));
        Assert.Contains(recap.Warnings, w => w.Contains("lent", StringComparison.Ordinal));
        Assert.Contains(recap.Warnings, w => w.Contains("inconnu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cibles_proposees_sans_le_disque_d_origine()
    {
        using var bench = MoveBench.Create("dossier");
        var targets = await bench.Start().Service.ListTargetsAsync(bench.Source, default);
        var target = Assert.Single(targets);
        Assert.Equal(@"D:\", target.Volume.Root);
        Assert.Equal(1, target.Disk?.Number);
        Assert.False(target.IsBlocked);
    }

    [Fact]
    public async Task Jamais_deux_deplacements_ouverts_au_meme_endroit()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        var first = await session.Service.SimulateAsync(bench.Request, null, default);
        var second = await session.Service.SimulateAsync(bench.Request, null, default);
        await session.Service.ExecuteAsync(first.Confirm(), null, default);

        // Simulé avant, exécuté après : refusé au moment d'agir.
        var report = await session.Service.ExecuteAsync(second.Confirm(), null, default);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.StartsWith("Rien n'a été modifié", report.Summary, StringComparison.Ordinal);

        foreach (var path in new[] { bench.Source, bench.Source + @"\Sous" })
        {
            var recap = (await session.Service.SimulateAsync(bench.Request with { SourcePath = path }, null, default)).Recap;
            Assert.Contains(recap.Blockers, b => b.Contains("autre déplacement", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Cartes_des_dossiers_windows()
    {
        using var bench = MoveBench.Create("dossier connu");
        bench.OneDrive.Root = bench.Disk.KnownFolders[KnownFolderId.Desktop];
        bench.Disk.KnownFolders[KnownFolderId.Music] = MoveBench.Documents + @"\Musique";
        bench.Disk.KnownFolders[KnownFolderId.Videos] = @"\\serveur\videos";
        var folders = bench.Start().Service.ListKnownFolders().ToDictionary(f => f.Id, f => f.BlockedReason);
        Assert.Contains("OneDrive", folders[KnownFolderId.Desktop], StringComparison.Ordinal);
        Assert.Contains("Music", folders[KnownFolderId.Documents], StringComparison.Ordinal);
        Assert.Contains("Documents", folders[KnownFolderId.Music], StringComparison.Ordinal);
        Assert.NotNull(folders[KnownFolderId.Videos]);
        Assert.Null(folders[KnownFolderId.Pictures]);
    }

    [Fact]
    public async Task Noms_longs_accentues_et_sensibles_a_la_casse()
    {
        using var bench = MoveBench.Create("dossier avec lien");
        // 200 caractères : au-delà, les accents dépassent la limite en octets de certains systèmes de fichiers de test.
        bench.Original(new string('n', 200) + ".txt", "nom long");
        bench.Original(@"Été à Çà et là\Œuvre – n°1 ☂.txt", "accents");
        bench.Original(string.Join('\\', Enumerable.Repeat("dossier profond numéro un", 12)) + @"\fin.txt", "profond");
        var session = bench.Start();
        Assert.Equal(ActionOutcome.Succeeded, (await session.MoveAsync(bench.Request)).Outcome);
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Dates_reportees_sur_fichiers_et_dossiers()
    {
        using var bench = MoveBench.Create("dossier");
        var date = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(bench.Disk.Host(bench.Source + @"\Sous\rapport.txt"), date);
        Directory.SetLastWriteTimeUtc(bench.Disk.Host(bench.Source + @"\Sous"), date.AddDays(1));
        Directory.SetLastWriteTimeUtc(bench.Disk.Host(bench.Source), date.AddDays(2));
        await bench.Start().MoveAsync(bench.Request);
        Assert.Equal(date, File.GetLastWriteTimeUtc(bench.Disk.Host(bench.Destination + @"\Sous\rapport.txt")));
        Assert.Equal(date.AddDays(1), Directory.GetLastWriteTimeUtc(bench.Disk.Host(bench.Destination + @"\Sous")));
        Assert.Equal(date.AddDays(2), Directory.GetLastWriteTimeUtc(bench.Disk.Host(bench.Destination)));
    }

    private static Task AssertBlockedAsync(Action<MoveBench, MoveSession> arrange, params string[] expected) =>
        AssertBlockedAsync(
            "dossier",
            (bench, session) =>
            {
                arrange(bench, session);
                return bench.Request;
            },
            expected);

    private static Task AssertBlockedAsync(Func<MoveBench, MoveRequest> arrange, string? expected = null, string scenario = "dossier") =>
        AssertBlockedAsync(scenario, (bench, _) => arrange(bench), expected is null ? [] : [expected]);

    private static async Task AssertBlockedAsync(string scenario, Func<MoveBench, MoveSession, MoveRequest> arrange, string[] expected)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var request = arrange(bench, session);
        var simulation = await session.Service.SimulateAsync(request, null, default);
        Assert.NotEmpty(simulation.Recap.Blockers);
        Assert.Throws<InvalidOperationException>(simulation.Confirm);
        Assert.All(expected, e => Assert.Contains(simulation.Recap.Blockers, b => b.Contains(e, StringComparison.Ordinal)));
        Assert.Equal(0, session.Faults.Count);
        bench.AssertNothingLost();
    }
}
