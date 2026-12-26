using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>
/// Vraie coupure de courant : en plus d'arrêter le programme, elle efface ce que chaque disque n'avait pas encore écrit.
/// C: et D: perdent indépendamment, donc une écriture récente de C: peut survivre à une plus ancienne de D:.
/// </summary>
public class MovePowerLossTests
{
    private static readonly (string Name, Func<char, double> Kept)[] Losses =
    [
        ("tout", _ => 0),
        ("D: seulement", drive => drive == 'D' ? 0 : 1),
        ("C: seulement", drive => drive == 'C' ? 0 : 1),
        ("la fin", _ => 0.5),
    ];

    public static TheoryData<string, bool> Cases
    {
        get
        {
            var cases = new TheoryData<string, bool>();
            foreach (var scenario in new[] { "dossier connu", "dossier", "dossier avec lien", "fichier" })
            {
                cases.Add(scenario, true);
                cases.Add(scenario, false);
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Coupure_pendant_un_deplacement_complet(string scenario, bool journalFlushesSource) =>
        ForEachLossAsync(scenario, journalFlushesSource, async (bench, session) =>
        {
            await session.MoveAsync(bench.Request);
            await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        });

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Coupure_pendant_un_retour(string scenario, bool journalFlushesSource) =>
        ForEachLossAsync(scenario, journalFlushesSource, async (bench, session) =>
        {
            await session.MoveAsync(bench.Request);
            await session.RollbackAsync((await session.OnlyJobAsync()).Id);
        });

    [Theory]
    [InlineData("dossier connu")]
    [InlineData("dossier avec lien")]
    public async Task Nom_final_perdu_alors_que_la_copie_est_en_service(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        LoseFinalName(bench, job);

        var broken = await session.OnlyJobAsync();
        Assert.True(broken is { WasInterrupted: true, CanResume: true });
        Assert.False((await session.Service.SimulateFinalizeAsync(job.Id, default)).Recap.CanConfirm);
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        bench.AssertAwaiting(await session.OnlyJobAsync());
        await session.FinalizeAsync(job.Id);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Nom_final_perdu_pendant_la_suppression_des_originaux()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        using var cancellation = new CancellationTokenSource();
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal DeleteDone")
            {
                cancellation.Cancel();
            }
        };
        await session.FinalizeAsync(job.Id, cancellation.Token);
        LoseFinalName(bench, job);
        bench.AssertNothingLost();
        Assert.Equal(ActionOutcome.Succeeded, (await bench.Start().ResumeAsync(job.Id)).Outcome);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Changement_d_emplacement_windows_perdu_apres_la_bascule()
    {
        // Le registre est revenu en arrière alors que le journal dit « fait ».
        using var bench = MoveBench.Create("dossier connu");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        bench.Disk.KnownFolders[KnownFolderId.Documents] = bench.Source;
        var job = await session.OnlyJobAsync();
        Assert.True(job is { WasInterrupted: true, CanResume: true, CanRollBack: true });
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        Assert.Equal(bench.Destination, bench.Disk.KnownFolders[KnownFolderId.Documents]);
        await session.FinalizeAsync(job.Id);
        bench.AssertCompleted();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Emplacement_windows_change_a_moitie(bool back)
    {
        // L'appel échoue après avoir tout de même changé l'emplacement.
        using var bench = MoveBench.Create("dossier connu");
        var session = bench.Start();
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name.StartsWith("dossier Windows", StringComparison.Ordinal))
            {
                throw new IOException("Échec en cours de route.");
            }
        };
        Assert.Equal(ActionOutcome.Failed, (await session.MoveAsync(bench.Request)).Outcome);
        Assert.Equal(bench.Destination, bench.Disk.KnownFolders[KnownFolderId.Documents]);
        session.Faults.AfterEffect = null;
        var job = await session.OnlyJobAsync();
        if (back)
        {
            await session.RollbackAsync(job.Id);
            bench.AssertRolledBack();
        }
        else
        {
            Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
            bench.AssertAwaiting(await session.OnlyJobAsync());
        }
    }

    [Fact]
    public async Task Emplacement_windows_illisible_au_milieu_de_nulle_part()
    {
        using var bench = MoveBench.Create("dossier connu");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        bench.Disk.KnownFolders[KnownFolderId.Documents] = @"E:\Ailleurs";
        var job = await session.OnlyJobAsync();
        Assert.Equal(ActionOutcome.Failed, (await session.FinalizeAsync(job.Id)).Outcome);
        var report = await session.RollbackAsync(job.Id);

        // Un emplacement que nous n'avons pas choisi n'est jamais remplacé.
        Assert.Equal(@"E:\Ailleurs", bench.Disk.KnownFolders[KnownFolderId.Documents]);
        Assert.Contains(report.Issues, i => i.Item == @"E:\Ailleurs");
        bench.AssertOriginalsAt(bench.Source);
    }

    private static void LoseFinalName(MoveBench bench, MoveJob job)
    {
        var container = MoveNames.Partial(bench.Destination, job.Id);
        bench.Disk.AddFolder(container);
        Directory.Move(bench.Disk.Host(bench.Destination), Path.Combine(bench.Disk.Host(container), "contenu"));
    }

    private static async Task ForEachLossAsync(string scenario, bool journalFlushesSource, Func<MoveBench, MoveSession, Task> run)
    {
        IReadOnlyList<string> log;
        using (var bench = Create(scenario, journalFlushesSource))
        {
            var session = bench.Start();
            await run(bench, session);
            log = session.Faults.Log;
        }

        await Parallel.ForEachAsync(
            from n in FaultSampling.Operations(log)
            from kind in new[] { CrashKind.Torn, CrashKind.After }
            from loss in FaultSampling.IsExhaustive ? Losses : [Losses[n % 2]]
            select (n, kind, loss),
            async (item, _) =>
            {
                try
                {
                    await RunOneAsync(scenario, journalFlushesSource, run, item.n, item.kind, item.loss.Kept);
                }
                catch (Exception e) when (e is not CrashException)
                {
                    throw new InvalidOperationException(
                        $"Coupure {item.kind} à l'écriture {item.n} ({log[item.n - 1]}), cache perdu : {item.loss.Name}. {e.Message}", e);
                }
            });
    }

    private static MoveBench Create(string scenario, bool journalFlushesSource) =>
        MoveBench.Create(scenario, small: true, new PortableDisk { HasVolatileCache = true, JournalFlushesSource = journalFlushesSource });

    private static async Task RunOneAsync(
        string scenario, bool journalFlushesSource, Func<MoveBench, MoveSession, Task> run, int n, CrashKind kind, Func<char, double> kept)
    {
        using var bench = Create(scenario, journalFlushesSource);
        var faults = new FaultInjector { CrashAt = n, Kind = kind, PowerLost = () => bench.Disk.LosePower(kept) };
        await Assert.ThrowsAsync<CrashException>(() => run(bench, bench.Start(faults)));
        bench.AssertNothingLost();

        // Une écriture sur deux est reprise, l'autre annulée : les deux chemins voient tous les types de coupure.
        var back = n % 2 == 0;
        var session = bench.Start();
        for (var round = 0; round < 4; round++)
        {
            var jobs = await session.Service.ListOpenJobsAsync(default);
            if (jobs.Count == 0)
            {
                break;
            }

            var job = Assert.Single(jobs);
            Assert.Null(job.Problem);
            var report = back && job.CanRollBack ? await session.RollbackAsync(job.Id)
                : job.CanResume ? await session.ResumeAsync(job.Id)
                : await session.FinalizeAsync(job.Id);
            Assert.True(report.Outcome is ActionOutcome.Succeeded or ActionOutcome.Partial, report.Summary);
            bench.AssertNothingLost();
        }

        Assert.Empty(await session.Service.ListOpenJobsAsync(default));

        // Où que Windows ou le lien mène, l'utilisateur y trouve tout. Sans l'un ni l'autre, un des deux emplacements est
        // complet ; l'autre peut garder des restes si ses dernières suppressions ont été perdues.
        var inService = bench.Request.KnownFolder is { } id ? bench.Disk.KnownFolders[id]
            : bench.Request.LeaveLink ? bench.Disk.Links.GetValueOrDefault(bench.Source) ?? bench.Source
            : bench.Originals.All(o => bench.Disk.Exists(bench.Destination + (o.Key.Length == 0 ? "" : '\\' + o.Key))) ? bench.Destination
            : bench.Source;
        bench.AssertOriginalsAt(inService);
    }
}
