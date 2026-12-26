using PcOptimizer.Core.Actions;

namespace PcOptimizer.Tests.Core.Actions;

public class SimulationTests
{
    private sealed record Plan(string Name);

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ActionRecap Recap(params string[] blockers) =>
        new() { Title = "t", Description = "d", Blockers = blockers };

    [Fact]
    public void Un_plan_confirme_ne_s_execute_qu_une_fois()
    {
        var confirmed = new Simulation<Plan>(new("a"), Recap()).Confirm();
        Assert.Equal("a", confirmed.Consume().Name);
        Assert.Throws<InvalidOperationException>(() => confirmed.Consume());
    }

    [Fact]
    public void Une_simulation_bloquee_ne_peut_pas_etre_confirmee() =>
        Assert.Throws<InvalidOperationException>(() => new Simulation<Plan>(new("a"), Recap("disque en panne")).Confirm());

    [Fact]
    public void Une_simulation_ne_se_confirme_qu_une_fois()
    {
        var simulation = new Simulation<Plan>(new("a"), Recap());
        simulation.Confirm();
        Assert.Throws<InvalidOperationException>(() => simulation.Confirm());
    }

    [Fact]
    public void Une_simulation_perimee_est_refusee()
    {
        var time = new ManualTime();
        var simulation = new Simulation<Plan>(new("a"), Recap(), time);
        time.Now += Simulation<Plan>.Validity + TimeSpan.FromSeconds(1);
        Assert.Throws<PlanExpiredException>(() => simulation.Confirm());
    }

    [Fact]
    public void Une_confirmation_perimee_est_refusee()
    {
        var time = new ManualTime();
        var confirmed = new Simulation<Plan>(new("a"), Recap(), time).Confirm();
        time.Now += Simulation<Plan>.Validity + TimeSpan.FromSeconds(1);
        Assert.Throws<PlanExpiredException>(() => confirmed.Consume());
    }
}
