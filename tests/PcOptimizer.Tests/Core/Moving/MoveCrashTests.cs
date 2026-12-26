using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>
/// Coupure à CHAQUE écriture d'un déplacement complet (journal, fichiers, bascule, suppression), puis reprise ou retour
/// par des services neufs. L'invariant est contrôlé juste après la coupure et à la fin.
/// </summary>
public class MoveCrashTests
{
    public static TheoryData<string> Scenarios => ["dossier connu", "dossier", "dossier avec lien", "fichier"];

    private static readonly CrashKind[] Kinds = [CrashKind.Before, CrashKind.Torn, CrashKind.After];

    /// <summary>Seconde coupure : à chaque écriture, ou une sur onze sous Windows. Voir <see cref="FaultSampling"/>.</summary>
    private static readonly int SecondCrashStep = FaultSampling.IsExhaustive ? 1 : 11;

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Coupure_a_chaque_ecriture_puis_reprise(string scenario)
    {
        var log = await LogAsync(scenario, small: false, RunWholeMoveAsync);
        Assert.True(log.Count > 20, "Trop peu d'opérations comptées : " + log.Count);
        await ForEachCrashAsync(log, async (n, kind) =>
        {
            using var bench = MoveBench.Create(scenario);
            await CrashAsync(bench, n, kind, RunWholeMoveAsync);
            await GoForwardAsync(bench);
            bench.AssertCompleted();
        });
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Coupure_a_chaque_ecriture_puis_retour(string scenario)
    {
        var log = await LogAsync(scenario, small: false, RunWholeMoveAsync);
        await ForEachCrashAsync(log, async (n, kind) =>
        {
            using var bench = MoveBench.Create(scenario);
            await CrashAsync(bench, n, kind, RunWholeMoveAsync);
            await GoBackAsync(bench);
        });
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Coupure_a_chaque_ecriture_du_retour_puis_reprise(string scenario)
    {
        static async Task MoveThenRollBackAsync(MoveBench bench, MoveSession session)
        {
            await session.MoveAsync(bench.Request);
            await session.RollbackAsync((await session.OnlyJobAsync()).Id);
        }

        var log = await LogAsync(scenario, small: false, MoveThenRollBackAsync);
        var forward = await LogAsync(scenario, small: false, (bench, session) => session.MoveAsync(bench.Request));
        await ForEachCrashAsync(log, async (n, kind) =>
        {
            using var bench = MoveBench.Create(scenario);
            await CrashAsync(bench, n, kind, MoveThenRollBackAsync);
            await GoBackAsync(bench);
            bench.AssertRolledBack();
        }, first: forward.Count + 1);
    }

    [Theory]
    [InlineData("dossier connu", false)]
    [InlineData("dossier connu", true)]
    [InlineData("dossier", false)]
    [InlineData("dossier", true)]
    [InlineData("dossier avec lien", false)]
    [InlineData("dossier avec lien", true)]
    [InlineData("fichier", false)]
    [InlineData("fichier", true)]
    public async Task Deux_coupures_de_suite(string scenario, bool back)
    {
        Func<MoveBench, FaultInjector?, Task> recover = back ? GoBackAsync : GoForwardAsync;
        var log = await LogAsync(scenario, small: true, RunWholeMoveAsync);
        await ForEachCrashAsync(log, async (n, kind) =>
        {
            for (var second = 1 + (n % SecondCrashStep); ; second += SecondCrashStep)
            {
                var reached = false;
                foreach (var secondKind in new[] { CrashKind.Before, CrashKind.Torn })
                {
                    using var bench = MoveBench.Create(scenario, small: true);
                    await CrashAsync(bench, n, kind, RunWholeMoveAsync);
                    var faults = new FaultInjector { CrashAt = second, Kind = secondKind };
                    try
                    {
                        await recover(bench, faults);
                    }
                    catch (CrashException)
                    {
                        reached = true;
                    }

                    bench.AssertNothingLost();
                    await recover(bench, null);
                    bench.AssertNothingLost();
                }

                if (!reached)
                {
                    return;
                }
            }
        }, kinds: [CrashKind.Before, CrashKind.Torn]);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task L_echantillon_de_Windows_couvre_chaque_type_d_etape(string scenario)
    {
        var log = await LogAsync(scenario, small: false, RunWholeMoveAsync);
        var sample = FaultSampling.OnePerKind(log);
        Assert.Equal(
            log.Select(FaultSampling.KindOf).Distinct().Order(StringComparer.Ordinal),
            sample.Select(n => FaultSampling.KindOf(log[n - 1])).Distinct().Order(StringComparer.Ordinal));
        Assert.Contains(log.Count, sample);
        Assert.True(sample.Count < log.Count);
        foreach (var action in new[] { "copie", "renommage", "suppression", "journal Planned", "journal Completed" })
        {
            Assert.Contains(sample, n => log[n - 1].StartsWith(action, StringComparison.Ordinal));
        }
    }

    private static async Task RunWholeMoveAsync(MoveBench bench, MoveSession session)
    {
        await session.MoveAsync(bench.Request);
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
    }

    private static async Task<IReadOnlyList<string>> LogAsync(string scenario, bool small, Func<MoveBench, MoveSession, Task> run)
    {
        using var bench = MoveBench.Create(scenario, small);
        var session = bench.Start();
        await run(bench, session);
        bench.AssertNothingLost();
        return session.Faults.Log;
    }

    private static Task ForEachCrashAsync(
        IReadOnlyList<string> log, Func<int, CrashKind, Task> body, int first = 1, CrashKind[]? kinds = null) =>
        Parallel.ForEachAsync(
            from n in FaultSampling.Operations(log, first)
            from kind in kinds ?? Kinds
            select (n, kind),
            async (item, _) =>
            {
                try
                {
                    await body(item.n, item.kind);
                }
                catch (Exception e) when (e is not CrashException)
                {
                    throw new InvalidOperationException($"Coupure {item.kind} à l'écriture {item.n} : {e.Message}", e);
                }
            });

    private static async Task CrashAsync(MoveBench bench, int n, CrashKind kind, Func<MoveBench, MoveSession, Task> run)
    {
        await Assert.ThrowsAsync<CrashException>(() => run(bench, bench.Start(new FaultInjector { CrashAt = n, Kind = kind })));

        // Aucun verrou ne survit à une exception, même imprévue : on peut reprendre sans relancer l'application.
        var storage = bench.Journals ?? new FileMoveJournalStorage(bench.Disk.JournalDirectory);
        Assert.DoesNotContain(storage.List(), storage.IsInUse);
        bench.AssertNothingLost();
    }

    private static Task GoForwardAsync(MoveBench bench) => GoForwardAsync(bench, null);

    /// <summary>Redémarre et mène le déplacement jusqu'à la suppression des originaux.</summary>
    private static async Task GoForwardAsync(MoveBench bench, FaultInjector? faults)
    {
        var session = bench.Start(faults);
        var jobs = await session.Service.ListOpenJobsAsync(default);
        if (jobs.Count == 0)
        {
            if (bench.Disk.Exists(bench.Destination))
            {
                bench.AssertCompleted();
                return;
            }

            // Coupure avant la première ligne du journal : rien n'a commencé, l'utilisateur relance.
            bench.AssertRolledBack();
            await session.MoveAsync(bench.Request);
        }
        else if (jobs[0].Stage != MoveStage.AwaitingConfirmation)
        {
            Assert.True(jobs[0].WasInterrupted && jobs[0].CanResume);
            var report = await session.ResumeAsync(jobs[0].Id);
            Assert.True(report.Outcome == PcOptimizer.Core.Actions.ActionOutcome.Succeeded, report.Summary);
        }

        bench.AssertNothingLost();
        jobs = await session.Service.ListOpenJobsAsync(default);
        if (jobs.Count > 0)
        {
            bench.AssertAwaiting(Assert.Single(jobs));
            var report = await session.FinalizeAsync(jobs[0].Id);
            Assert.True(report.Outcome == PcOptimizer.Core.Actions.ActionOutcome.Succeeded, report.Summary);
        }

        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        bench.AssertCompleted();
    }

    private static Task GoBackAsync(MoveBench bench) => GoBackAsync(bench, null);

    /// <summary>Redémarre et revient en arrière ; si la suppression des originaux a commencé, seule la suite est possible.</summary>
    private static async Task GoBackAsync(MoveBench bench, FaultInjector? faults)
    {
        var session = bench.Start(faults);
        var jobs = await session.Service.ListOpenJobsAsync(default);
        if (jobs.Count == 0)
        {
            if (bench.Disk.Exists(bench.Destination))
            {
                bench.AssertCompleted();
            }
            else
            {
                bench.AssertRolledBack();
            }

            return;
        }

        var job = jobs[0];
        Assert.Equal(job.Stage != MoveStage.DeletingOriginals, job.CanRollBack);
        var report = job.CanRollBack ? await session.RollbackAsync(job.Id) : await session.ResumeAsync(job.Id);
        Assert.True(report.Outcome == PcOptimizer.Core.Actions.ActionOutcome.Succeeded, report.Summary);
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        if (job.CanRollBack)
        {
            bench.AssertRolledBack();
        }
        else
        {
            bench.AssertCompleted();
        }
    }
}
