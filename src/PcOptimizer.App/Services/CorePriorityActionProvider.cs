using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Services;

/// <summary>Relie l'accueil au calcul des actions prioritaires de Core.</summary>
public sealed class CorePriorityActionProvider : IPriorityActionProvider
{
    public IReadOnlyList<PriorityActionItem> GetActions(DiagnosticSnapshot snapshot, Verdict verdict) =>
        [.. PriorityActions.Build(verdict, snapshot).Select(a => new PriorityActionItem(a.Title, a.Sentence, a.GainText, a.Screen))];
}
