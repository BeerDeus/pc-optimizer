using PcOptimizer.Core.Actions;

namespace PcOptimizer.App.ViewModels;

/// <summary>Mots et couleur d'une issue, communs au résultat affiché et à l'historique.</summary>
public static class OutcomeTexts
{
    public static (string Text, BadgeTone Tone) Describe(ActionOutcome outcome) => outcome switch
    {
        ActionOutcome.Succeeded => ("Réussi", BadgeTone.Good),
        ActionOutcome.Partial => ("En partie", BadgeTone.Attention),
        ActionOutcome.Cancelled => ("Arrêté", BadgeTone.Neutral),
        _ => ("Échec", BadgeTone.Danger),
    };
}
