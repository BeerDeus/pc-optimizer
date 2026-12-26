namespace PcOptimizer.Core.Actions;

/// <summary>Niveau de risque, toujours affiché en couleur ET en texte.</summary>
public enum RiskLevel
{
    /// <summary>Aucun effet durable.</summary>
    None,
    Low,
    Medium,
    High,
}

public enum Reversibility
{
    /// <summary>L'application sait annuler l'action.</summary>
    Reversible,

    /// <summary>Le contenu supprimé est recréé automatiquement par son programme.</summary>
    Regenerated,

    /// <summary>Aucun retour en arrière. Jamais coché par défaut.</summary>
    Irreversible,
}

public enum ActionOutcome
{
    Succeeded,

    /// <summary>Une partie des éléments a été ignorée ; voir <see cref="ExecutionReport.Issues"/>.</summary>
    Partial,
    Cancelled,
    Failed,
}

public enum VerificationState
{
    Verified,
    Mismatch,

    /// <summary>Le résultat n'a pas pu être contrôlé : on le dit au lieu de l'affirmer.</summary>
    NotVerifiable,
}

/// <summary>Une ligne du récapitulatif montré avant confirmation.</summary>
public sealed record RecapLine(string Label, string Value, RiskLevel Risk = RiskLevel.None);

/// <summary>Tout ce que l'utilisateur doit lire avant de confirmer.</summary>
public sealed record ActionRecap
{
    public required string Title { get; init; }

    /// <summary>Phrase simple décrivant ce qui va se passer.</summary>
    public required string Description { get; init; }

    public IReadOnlyList<RecapLine> Lines { get; init; } = [];

    /// <summary>Gain estimé, ou <c>null</c> si inconnu.</summary>
    public long? EstimatedGainBytes { get; init; }

    public RiskLevel Risk { get; init; }

    public Reversibility Reversibility { get; init; }

    public bool RequiresElevation { get; init; }

    /// <summary>Vrai pour les actions système : l'UI propose alors un point de restauration.</summary>
    public bool SuggestRestorePoint { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Raisons d'interdiction. S'il y en a une seule, la confirmation est impossible.</summary>
    public IReadOnlyList<string> Blockers { get; init; } = [];

    public bool CanConfirm => Blockers.Count == 0;
}

/// <summary>Élément ignoré ou en erreur, avec une explication lisible.</summary>
public sealed record ActionIssue(string Item, string Reason);

public sealed record VerificationResult(VerificationState State, string Message);

public sealed record ExecutionReport
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string Title { get; init; }

    public required ActionOutcome Outcome { get; init; }

    /// <summary>Phrase de conclusion affichable telle quelle.</summary>
    public required string Summary { get; init; }

    /// <summary>Espace réellement libéré, mesuré et non recopié de l'estimation.</summary>
    public long? FreedBytes { get; init; }

    public int ProcessedCount { get; init; }

    public IReadOnlyList<ActionIssue> Issues { get; init; } = [];

    public required VerificationResult Verification { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset FinishedAt { get; init; }
}
