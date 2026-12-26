using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Services;

/// <param name="Title">À l'infinitif : « Libérer de la place sur C: ».</param>
/// <param name="Sentence">Une phrase simple qui dit pourquoi.</param>
/// <param name="GainText">Affiché tel quel ; « Gain estimé » seulement avec un nombre d'octets. <c>null</c> = rien à annoncer.</param>
/// <param name="Screen">Écran où agir ; aucun bouton si l'écran n'est pas livré.</param>
public sealed record SuggestedAction(string Title, string Sentence, string? GainText, SuggestedScreen Screen);

public interface IPriorityActionProvider
{
    /// <summary>De la plus utile à la moins utile. L'Accueil en montre trois au plus.</summary>
    IReadOnlyList<SuggestedAction> GetActions(DiagnosticSnapshot snapshot, Verdict verdict);
}
