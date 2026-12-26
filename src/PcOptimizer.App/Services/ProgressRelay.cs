namespace PcOptimizer.App.Services;

/// <summary>Convertit l'avancement d'un service, sur le thread qui le publie.</summary>
public sealed class ProgressRelay<TIn, TOut>(IProgress<TOut> target, Func<TIn, TOut> convert) : IProgress<TIn>
{
    public void Report(TIn value) => target.Report(convert(value));
}
