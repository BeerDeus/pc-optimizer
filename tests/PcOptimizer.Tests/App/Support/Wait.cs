namespace PcOptimizer.Tests.App.Support;

internal static class Wait
{
    /// <summary>L'avancement est publié de façon asynchrone : on attend l'état au lieu d'une durée fixe.</summary>
    public static async Task UntilAsync(Func<bool> condition)
    {
        var limit = Environment.TickCount64 + 20_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < limit, "État attendu jamais atteint.");
            await Task.Delay(10);
        }
    }
}
