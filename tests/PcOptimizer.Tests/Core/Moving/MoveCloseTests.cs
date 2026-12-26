using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>Retirer de la liste un déplacement sans issue : jamais un fichier supprimé, toujours une explication.</summary>
public class MoveCloseTests
{
    public static TheoryData<string> Scenarios => ["dossier connu", "dossier", "dossier avec lien"];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Disque_cible_perdu_pendant_la_suppression_des_originaux(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var (session, job) = await InterruptDeletionAsync(bench);
        Assert.False(job.CanClose);
        Assert.False((await session.Service.SimulateCloseAsync(job.Id, default)).Recap.CanConfirm);

        var volume = bench.Disk.Volumes['D'];
        bench.Disk.Volumes.Remove('D');
        Assert.True((await session.OnlyJobAsync()).CanClose);
        var before = bench.Disk.AllFiles().Where(f => f.Key.StartsWith('C')).Select(f => f.Value).Order(StringComparer.Ordinal).ToList();
        var onTarget = bench.Disk.AllFiles().Where(f => f.Key.StartsWith('D')).ToDictionary();
        var simulation = await session.Service.SimulateCloseAsync(job.Id, default);
        Assert.Empty(simulation.Recap.Blockers);
        Assert.Equal(Reversibility.Irreversible, simulation.Recap.Reversibility);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("ne sont plus que", StringComparison.Ordinal));

        var report = await session.Service.CloseAsync(simulation.Confirm(), default);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Reason.Contains("ne l'effacez pas", StringComparison.Ordinal));
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));

        // Rien de supprimé, et les originaux restants sont de nouveau là où l'utilisateur les cherche.
        Assert.Equal(before, bench.Disk.AllFiles().Where(f => f.Key.StartsWith('C')).Select(f => f.Value).Order(StringComparer.Ordinal));
        Assert.Equal(onTarget, bench.Disk.AllFiles().Where(f => f.Key.StartsWith('D')).ToDictionary());
        bench.AssertNothingLost();
        Assert.Equal("majuscules", bench.Disk.ReadText(bench.Source + @"\Sous\Profond\NOTE.TXT"));
        Assert.Empty(bench.Disk.Links);
        if (bench.Request.KnownFolder is { } id)
        {
            Assert.Equal(bench.Source, bench.Disk.KnownFolders[id]);
        }

        // L'emplacement n'est plus réservé.
        bench.Disk.Volumes['D'] = volume;
        Assert.Empty((await session.Service.SimulateAsync(bench.Request, null, default)).Recap.Blockers);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Coupure_a_chaque_ecriture_de_la_cloture(string scenario)
    {
        var total = 0;
        for (var n = 0; n <= total; n++)
        {
            foreach (var kind in new[] { CrashKind.Before, CrashKind.Torn, CrashKind.After })
            {
                using var bench = MoveBench.Create(scenario);
                var (_, job) = await InterruptDeletionAsync(bench);
                bench.Disk.Volumes.Remove('D');
                var before = bench.Disk.AllFiles().Values.Order(StringComparer.Ordinal).ToList();
                var session = bench.Start(new FaultInjector { CrashAt = n == 0 ? -1 : n, Kind = kind });
                var simulation = await session.Service.SimulateCloseAsync(job.Id, default);
                if (n == 0)
                {
                    await session.Service.CloseAsync(simulation.Confirm(), default);
                    total = session.Faults.Count;
                    Assert.InRange(total, 2, 40);
                }
                else
                {
                    await Assert.ThrowsAsync<CrashException>(() => session.Service.CloseAsync(simulation.Confirm(), default));
                    var next = bench.Start();
                    foreach (var left in await next.Service.ListOpenJobsAsync(default))
                    {
                        Assert.True(left.CanClose);
                        if (left.Stage == MoveStage.Closing)
                        {
                            Assert.NotEqual(ActionOutcome.Failed, (await next.ResumeAsync(left.Id)).Outcome);
                        }
                        else
                        {
                            await next.Service.CloseAsync((await next.Service.SimulateCloseAsync(left.Id, default)).Confirm(), default);
                        }
                    }

                    Assert.Empty(await next.Service.ListOpenJobsAsync(default));
                }

                Assert.Equal(before, bench.Disk.AllFiles().Values.Order(StringComparer.Ordinal));
                Assert.Equal("majuscules", bench.Disk.ReadText(bench.Source + @"\Sous\Profond\NOTE.TXT"));
                Assert.Empty(bench.Disk.Links);
            }
        }
    }

    [Fact]
    public async Task Disque_revenu_apres_le_recapitulatif_la_reprise_est_preferee()
    {
        using var bench = MoveBench.Create("dossier avec lien");
        var (session, job) = await InterruptDeletionAsync(bench);
        var volume = bench.Disk.Volumes['D'];
        bench.Disk.Volumes.Remove('D');
        var simulation = await session.Service.SimulateCloseAsync(job.Id, default);
        bench.Disk.Volumes['D'] = volume;
        var report = await session.Service.CloseAsync(simulation.Confirm(), default);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("reprenez", report.Summary, StringComparison.Ordinal);
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Disque_cible_en_panne_mais_lisible_rien_ne_bouge()
    {
        using var bench = MoveBench.Create("dossier connu");
        var (session, job) = await InterruptDeletionAsync(bench);
        bench.Storage.TargetDisk = bench.Storage.TargetDisk with { Health = new() { State = HealthState.Unhealthy } };
        var before = bench.Disk.AllFiles();
        var simulation = await session.Service.SimulateCloseAsync(job.Id, default);
        await session.Service.CloseAsync(simulation.Confirm(), default);
        Assert.Equal(before, bench.Disk.AllFiles());

        // La copie est complète et lisible : c'est elle que Windows doit continuer à montrer.
        Assert.Equal(bench.Destination, bench.Disk.KnownFolders[KnownFolderId.Documents]);
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
    }

    [Fact]
    public async Task Refus_de_windows_note_sans_empecher_la_cloture()
    {
        using var bench = MoveBench.Create("dossier connu");
        var (session, job) = await InterruptDeletionAsync(bench);
        bench.Disk.Volumes.Remove('D');
        session.KnownFolders.Refuse = true;
        var simulation = await session.Service.SimulateCloseAsync(job.Id, default);
        var report = await session.Service.CloseAsync(simulation.Confirm(), default);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Reason.Contains("remis en service", StringComparison.Ordinal));
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
    }

    [Fact]
    public async Task Refusee_tant_qu_une_vraie_issue_existe()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        Assert.False(job.CanClose);

        // Cible perdue mais originaux complets : le retour suffit et ne perd aucune vérification.
        bench.Disk.Volumes.Remove('D');
        Assert.False((await session.OnlyJobAsync()).CanClose);
        var recap = (await session.Service.SimulateCloseAsync(job.Id, default)).Recap;
        Assert.Contains(recap.Blockers, b => b.Contains("revenir", StringComparison.Ordinal));
        Assert.False((await session.Service.SimulateCloseAsync(Guid.NewGuid(), default)).Recap.CanConfirm);
    }

    [Fact]
    public async Task Disque_d_origine_perdu_la_cloture_est_possible()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        bench.Disk.Volumes.Remove('C');
        Assert.True((await session.OnlyJobAsync()).CanClose);
        await session.Service.CloseAsync((await session.Service.SimulateCloseAsync(job.Id, default)).Confirm(), default);
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        bench.AssertOriginalsAt(bench.Source);
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Journal_abime_archive_sans_toucher_aux_fichiers(int line)
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var id = (await session.OnlyJobAsync()).Id;
        var journal = Path.Combine(bench.Disk.JournalDirectory, id.ToString("N") + ".jsonl");
        var lines = await File.ReadAllLinesAsync(journal);
        lines[line] = "abîmé";
        await File.WriteAllTextAsync(journal, string.Join('\n', lines) + '\n');
        var bytes = await File.ReadAllBytesAsync(journal);
        var before = bench.Disk.AllFiles();

        // Une archive du même nom existe déjà : elle n'est pas écrasée.
        var archives = Path.Combine(bench.Disk.JournalDirectory, "archives");
        Directory.CreateDirectory(archives);
        await File.WriteAllTextAsync(Path.Combine(archives, id.ToString("N") + ".jsonl"), "ancienne");

        Assert.True((await session.OnlyJobAsync()).CanClose);
        var simulation = await session.Service.SimulateCloseAsync(id, default);
        Assert.Contains(simulation.Recap.Lines, l => l.Value.Contains("archives", StringComparison.Ordinal));
        Assert.Equal(line > 0, simulation.Recap.Lines.Any(l => l.Value == bench.Source));
        var report = await session.Service.CloseAsync(simulation.Confirm(), default);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Equal(before, bench.Disk.AllFiles());
        Assert.False(File.Exists(journal));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(archives, id.ToString("N") + " (2).jsonl")));
        Assert.Equal("ancienne", await File.ReadAllTextAsync(Path.Combine(archives, id.ToString("N") + ".jsonl")));
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        Assert.True((await session.Service.SimulateAsync(bench.Request, null, default)).Recap.CanConfirm);
    }

    [Fact]
    public async Task Journal_sain_ou_occupe_jamais_archive()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var id = (await session.OnlyJobAsync()).Id;
        var storage = new FileMoveJournalStorage(bench.Disk.JournalDirectory);
        Assert.Null(storage.Archive(id, _ => false));
        using (storage.Open(id))
        {
            Assert.Throws<MoveJobBusyException>(() => storage.Archive(id, _ => true));
            Assert.False((await session.Service.SimulateCloseAsync(id, default)).Recap.CanConfirm);
        }

        Assert.Equal([id], storage.List());
    }

    /// <summary>Confirmation arrêtée après la suppression du premier original.</summary>
    private static async Task<(MoveSession Session, MoveJob Job)> InterruptDeletionAsync(MoveBench bench)
    {
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        using var cancellation = new CancellationTokenSource();
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal DeleteDone")
            {
                cancellation.Cancel();
            }
        };
        var report = await session.FinalizeAsync((await session.OnlyJobAsync()).Id, cancellation.Token);
        session.Faults.AfterEffect = null;
        Assert.Equal(ActionOutcome.Cancelled, report.Outcome);
        Assert.Equal(1, report.ProcessedCount);
        return (session, await session.OnlyJobAsync());
    }
}
