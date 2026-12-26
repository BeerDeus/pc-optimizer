using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Common;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class OperationHostTests
{
    private readonly FakeServices _log = new();

    [Fact]
    public async Task Une_seule_operation_a_la_fois()
    {
        var host = new OperationHost(_log);
        var release = new TaskCompletionSource();
        var first = host.RunAsync("A", (_, _) => release.Task);
        Assert.Equal(OperationStatus.Busy, (await host.RunAsync("B", (_, _) => throw new InvalidOperationException())).Status);
        Assert.Equal("A", host.Title);
        release.SetResult();
        Assert.Equal(OperationStatus.Completed, (await first).Status);
        Assert.False(host.IsRunning);
    }

    [Fact]
    public async Task Affiche_un_avancement_reel_ou_dit_qu_il_est_inconnu()
    {
        var host = new OperationHost(_log);
        var start = new TaskCompletionSource();
        var next = new TaskCompletionSource();
        var end = new TaskCompletionSource();
        var run = host.RunAsync("A", async (progress, _) =>
        {
            await start.Task;
            progress.Report(new OperationProgress(0.5, "Lecture"));
            await next.Task;
            progress.Report(new OperationProgress(null, "Attente de Windows"));
            await end.Task;
        });
        Assert.True(host.IsIndeterminate);
        start.SetResult();
        await Wait.UntilAsync(() => host.Message == "Lecture");
        Assert.False(host.IsIndeterminate);
        Assert.Equal("50\u00A0%", host.PercentText);
        next.SetResult();
        await Wait.UntilAsync(() => host.Message == "Attente de Windows");
        Assert.True(host.IsIndeterminate);
        Assert.Null(host.PercentText);
        end.SetResult();
        await run;
    }

    [Fact]
    public async Task Annuler_reste_visible_jusqu_a_l_arret_reel()
    {
        var host = new OperationHost(_log);
        var stop = new TaskCompletionSource();
        var run = host.RunAsync("A", async (_, token) =>
        {
            await stop.Task;
            token.ThrowIfCancellationRequested();
        });
        host.CancelCommand.Execute(null);
        Assert.True(host.IsRunning);
        Assert.Equal("Annulation en cours…", host.Message);
        Assert.False(host.CancelCommand.CanExecute(null));
        stop.SetResult();
        Assert.Equal(OperationStatus.Cancelled, (await run).Status);
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public async Task Une_interruption_non_demandee_est_un_echec()
    {
        var host = new OperationHost(_log);
        var result = await host.RunAsync("A", (_, _) => throw new OperationCanceledException());
        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Single(_log.Errors);
    }
}
