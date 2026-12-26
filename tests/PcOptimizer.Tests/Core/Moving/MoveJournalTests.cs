using System.IO;
using System.Text;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

public class MoveJournalTests
{
    [Fact]
    public async Task Toute_ligne_abimee_ou_retiree_au_milieu_fige_le_deplacement()
    {
        using var reference = MoveBench.Create("dossier");
        var id = await InterruptBeforePromotionAsync(reference);
        var count = (await File.ReadAllLinesAsync(JournalOf(reference, id))).Length;
        for (var line = 0; line < count - 1; line++)
        {
            foreach (var remove in new[] { false, true })
            {
                if (remove && line == count - 2)
                {
                    // La ligne suivante devient une fin de journal illisible : même état qu'une coupure un pas plus tôt.
                    continue;
                }

                using var bench = MoveBench.Create("dossier");
                id = await InterruptBeforePromotionAsync(bench);
                var lines = (await File.ReadAllLinesAsync(JournalOf(bench, id))).ToList();
                if (remove)
                {
                    lines.RemoveAt(line);
                }
                else
                {
                    lines[line] = lines[line].Replace("\"At\":\"2", "\"At\":\"3", StringComparison.Ordinal);
                }

                await File.WriteAllTextAsync(JournalOf(bench, id), string.Join('\n', lines) + '\n');
                var before = bench.Disk.AllFiles();
                var session = bench.Start();
                var job = await session.OnlyJobAsync();
                Assert.NotNull(job.Problem);
                Assert.False(job.CanResume || job.CanRollBack);
                Assert.Equal(ActionOutcome.Failed, (await session.ResumeAsync(id)).Outcome);
                Assert.False((await session.Service.SimulateRollbackAsync(id, default)).Recap.CanConfirm);
                Assert.False((await session.Service.SimulateFinalizeAsync(id, default)).Recap.CanConfirm);
                Assert.Equal(0, session.Faults.Count);
                Assert.Equal(before, bench.Disk.AllFiles());
                if (line > 0)
                {
                    // Le plan est lisible : l'emplacement reste réservé.
                    Assert.Equal(bench.Source, job.Plan.SourcePath);
                    Assert.False((await session.Service.SimulateAsync(bench.Request, null, default)).Recap.CanConfirm);
                }
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Event\":\"Planned\"")]
    [InlineData("\0\0\0\0\0\0")]
    public async Task Journal_vide_ou_premiere_ligne_tronquee_ignore(string content)
    {
        using var bench = MoveBench.Create("dossier");
        Directory.CreateDirectory(bench.Disk.JournalDirectory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(JournalOf(bench, id), content);
        var session = bench.Start();
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        Assert.Equal(ActionOutcome.Failed, (await session.ResumeAsync(id)).Outcome);
        Assert.Equal(ActionOutcome.Succeeded, (await session.MoveAsync(bench.Request)).Outcome);
    }

    [Fact]
    public async Task Derniere_ligne_abimee_ignoree_puis_reprise()
    {
        using var bench = MoveBench.Create("dossier");
        var id = await InterruptBeforePromotionAsync(bench);
        await File.AppendAllTextAsync(JournalOf(bench, id), "{\"Event\":\"Compl\tété\n");
        var session = bench.Start();
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(id)).Outcome);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Fact]
    public async Task Journal_d_un_autre_deplacement_refuse()
    {
        using var bench = MoveBench.Create("dossier");
        var id = await InterruptBeforePromotionAsync(bench);
        var other = Guid.NewGuid();
        File.Move(JournalOf(bench, id), JournalOf(bench, other));
        var job = await bench.Start().OnlyJobAsync();
        Assert.NotNull(job.Problem);
    }

    [Fact]
    public async Task Deux_instances_ne_travaillent_pas_sur_le_meme_deplacement()
    {
        using var bench = MoveBench.Create("dossier");
        var id = await InterruptBeforePromotionAsync(bench);
        var session = bench.Start();
        using (new FileMoveJournalStorage(bench.Disk.JournalDirectory).Open(id))
        {
            var running = await session.OnlyJobAsync();
            Assert.False(running.WasInterrupted || running.CanResume || running.CanRollBack);
            var report = await session.ResumeAsync(id);
            Assert.Equal(ActionOutcome.Failed, report.Outcome);
            Assert.Contains("autre fenêtre", report.Summary, StringComparison.Ordinal);
            Assert.False((await session.Service.SimulateRollbackAsync(id, default)).Recap.CanConfirm);
        }

        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(id)).Outcome);
    }

    [Fact]
    public async Task Journal_impossible_a_creer_rien_ne_commence()
    {
        using var bench = MoveBench.Create("dossier");
        await File.WriteAllTextAsync(bench.Disk.JournalDirectory, "un fichier à la place du dossier");
        var session = bench.Start();
        var before = bench.Disk.AllFiles();
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        var report = await session.Service.ExecuteAsync(simulation.Confirm(), null, default);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Equal(before, bench.Disk.AllFiles());
    }

    [Fact]
    public void Apres_un_echec_d_ecriture_plus_rien_n_est_ajoute()
    {
        // La ligne coupée ne doit pas se retrouver au milieu d'un journal valide.
        using var bench = MoveBench.Create("dossier");
        var faults = new FaultInjector();
        var storage = new FaultyJournalStorage(new FileMoveJournalStorage(bench.Disk.JournalDirectory), faults);
        var plan = new MovePlan
        {
            JobId = Guid.NewGuid(),
            Request = bench.Request,
            SourcePath = bench.Source,
            DestinationPath = bench.Destination,
            IsDirectory = true,
            Files = [],
            Directories = [],
        };
        using (var journal = MoveJournal.Create(storage, plan, TimeProvider.System))
        {
            faults.Before = (_, _) => throw new IOException("Disque plein.");
            Assert.Throws<MoveJournalWriteException>(() => journal.Write(new(MoveEvent.ContainerIntent)));
            Assert.False(journal.State.ContainerStarted);
            faults.Before = null;
            Assert.Throws<MoveJournalWriteException>(() => journal.Write(new(MoveEvent.ContainerIntent)));
        }

        Assert.Single(MoveJournalCodec.Decode(storage.Read(plan.JobId), plan.JobId).Records);
    }

    [Fact]
    public void Aller_retour_de_tous_les_champs()
    {
        var plan = new MovePlan
        {
            JobId = Guid.NewGuid(),
            Request = new() { Kind = MoveKind.KnownFolder, KnownFolder = KnownFolderId.Pictures, SourcePath = @"C:\é", DestinationDirectory = @"D:\" },
            SourcePath = @"C:\é",
            DestinationPath = @"D:\é",
            IsDirectory = true,
            Files = [new("a\tb\nc.txt", 5, new DateTime(638_000_000_000_000_001, DateTimeKind.Utc))],
            Directories = ["d"],
            SkippedLinks = ["l"],
            SourceVolumeSerial = "1",
            DestinationVolumeSerial = "2",
        };
        var chain = MoveJournalCodec.Decode([], plan.JobId).Chain;
        var record = new MoveRecord(MoveEvent.CopyDone)
        {
            Sequence = 1,
            Index = 0,
            Size = 5,
            LastWriteUtc = plan.Files[0].LastWriteUtc,
            Fingerprint = new(5, "aa", new Dictionary<string, string> { [":Zone.Identifier"] = "bb" }),
        };
        byte[] bytes =
        [
            .. MoveJournalCodec.Encode(new(MoveEvent.Planned) { Plan = plan }, ref chain),
            .. MoveJournalCodec.Encode(record, ref chain),
        ];
        Assert.Equal(2, Encoding.UTF8.GetString(bytes).Count(c => c == '\n'));
        var state = MoveJobState.Replay(MoveJournalCodec.Decode(bytes, plan.JobId).Records);
        Assert.Equal(plan.Files, state.Plan.Files);
        Assert.Equal(plan.Request, state.Plan.Request);
        Assert.Equal(plan.Files[0].LastWriteUtc, state.Files[0].LastWriteUtc);
        Assert.True(record.Fingerprint.Matches(state.Files[0].Fingerprint!));
    }

    [Fact]
    public void Chaque_evenement_est_pris_en_charge()
    {
        // Un événement ajouté sans être traité rendrait tous les journaux illisibles à la reprise.
        var plan = new MovePlan
        {
            JobId = Guid.NewGuid(),
            Request = new() { Kind = MoveKind.UserItem, SourcePath = @"C:\a\b", DestinationDirectory = @"D:\" },
            SourcePath = @"C:\a\b",
            DestinationPath = @"D:\b",
            IsDirectory = true,
            Files = [new("x", 1, DateTime.UnixEpoch)],
            Directories = [],
        };
        foreach (var value in Enum.GetValues<MoveEvent>())
        {
            var state = MoveJobState.Replay([new(MoveEvent.Planned) { Plan = plan }]);
            state.Apply(new(value) { Plan = plan, Index = 0, Path = "x" });
        }
    }

    private static string JournalOf(MoveBench bench, Guid id) => Path.Combine(bench.Disk.JournalDirectory, id.ToString("N") + ".jsonl");

    private static async Task<Guid> InterruptBeforePromotionAsync(MoveBench bench)
    {
        var faults = new FaultInjector();
        faults.Before = (_, name) =>
        {
            if (name == "journal PromoteIntent")
            {
                throw new IOException("Arrêt.");
            }
        };
        var session = bench.Start(faults);
        Assert.Equal(ActionOutcome.Failed, (await session.MoveAsync(bench.Request)).Outcome);
        return (await session.OnlyJobAsync()).Id;
    }
}
