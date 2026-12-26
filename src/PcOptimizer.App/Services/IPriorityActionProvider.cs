using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Services;

/// <param name="Title">À l'infinitif : « Libérer de la place sur C: ».</param>
/// <param name="Sentence">Une phrase simple qui dit pourquoi.</param>
/// <param name="GainText">« environ 4,1 Go », « gain à mesurer », ou <c>null</c> si l'action ne libère pas d'espace.</param>
/// <param name="Screen">Écran où agir ; aucun bouton si l'écran n'est pas livré.</param>
public sealed record PriorityActionItem(string Title, string Sentence, string? GainText, SuggestedScreen Screen);

public interface IPriorityActionProvider
{
    /// <summary>De la plus utile à la moins utile. L'Accueil en montre trois au plus.</summary>
    IReadOnlyList<PriorityActionItem> GetActions(DiagnosticSnapshot snapshot, Verdict verdict);
}
