using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics.Collecting;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectRunnerTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task Une_lecture_bloquee_est_abandonnee_apres_le_delai()
    {
        using var release = new ManualResetEventSlim();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAsync<TimeoutException>(() => BoundedRead.RunAsync(
            token =>
            {
                token.Register(cancelled.SetResult);
                return release.Wait(Long);
            },
            Short,
            CancellationToken.None));
        // La lecture abandonnée est prévenue.
        await cancelled.Task.WaitAsync(Long);
        release.Set();
    }

    [Fact]
    public async Task L_annulation_n_attend_pas_une_lecture_bloquee()
    {
        using var release = new ManualResetEventSlim();
        using var source = new CancellationTokenSource(Short);
        var started = Stopwatch.GetTimestamp();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => BoundedRead.TryRunAsync(_ => release.Wait(Long), false, Long, source.Token));
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));
        release.Set();
    }

    [Fact]
    public async Task Une_lecture_en_panne_donne_la_valeur_de_repli()
    {
        Assert.Equal(7, await BoundedRead.TryRunAsync<int>(_ => throw new IOException(), 7, Long, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() => BoundedRead.RunAsync<int>(_ => throw new IOException(), Long, CancellationToken.None));
        Assert.Equal(3, await BoundedRead.RunAsync(_ => 3, Long, CancellationToken.None));
    }

    [Fact]
    public async Task Les_pannes_sont_isolees_et_l_avancement_est_reel()
    {
        var progress = new Recorder();
        var runner = new SourceRunner(progress, 4, CancellationToken.None);
        var results = await Task.WhenAll(
            runner.RunAsync("a", "A", -1, Long, _ => Task.FromResult(1)),
            runner.RunAsync("b", "B", -1, Long, _ => throw new InvalidOperationException()),
            runner.RunAsync("c", "C", -1, Short, async token =>
            {
                await Task.Delay(Long, token);
                return 3;
            }),
            // Une source qui s'annule toute seule est en panne, pas annulée par l'utilisateur.
            runner.RunAsync<int>("d", "D", -1, Long, _ => throw new OperationCanceledException()));
        Assert.Equal([1, -1, -1, -1], results);
        Assert.Equal(["B", "C", "D"], runner.Failures.Order());

        var fractions = progress.Items.Select(i => i.Fraction!.Value).ToList();
        Assert.Equal(fractions.Order(), fractions);
        Assert.Equal(0, fractions[0]);
        Assert.Equal(new OperationProgress(1, "Analyse terminée"), progress.Items[^1]);
        Assert.Equal(8, progress.Items.Count);
    }

    [Fact]
    public async Task L_annulation_traverse_l_isolation()
    {
        using var source = new CancellationTokenSource();
        var progress = new Recorder();
        var runner = new SourceRunner(progress, 1, source.Token);
        using var release = new ManualResetEventSlim();
        var task = runner.RunAsync("a", "A", 0, Long, _ =>
        {
            // Bloque sans tenir compte du jeton, comme le ferait un appel Windows.
            release.Wait(Long);
            return Task.FromResult(1);
        });
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(10)));
        release.Set();
        Assert.Empty(runner.Failures);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync("b", "B", 0, Long, _ => Task.FromResult(1)));
    }

    private sealed class Recorder : IProgress<OperationProgress>
    {
        private readonly List<OperationProgress> _items = [];

        public IReadOnlyList<OperationProgress> Items => _items;

        // SourceRunner notifie sous verrou : pas d'accès concurrent.
        public void Report(OperationProgress value) => _items.Add(value);
    }
}
