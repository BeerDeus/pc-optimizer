namespace PcOptimizer.Core.Common;

/// <summary>Avancement réel d'une opération longue.</summary>
/// <param name="Fraction">Entre 0 et 1, ou <c>null</c> si l'avancement ne peut pas être mesuré honnêtement.</param>
/// <param name="Message">Phrase courte affichable telle quelle.</param>
/// <param name="Detail">Détail technique facultatif (élément en cours).</param>
public sealed record OperationProgress(double? Fraction, string Message, string? Detail = null);
