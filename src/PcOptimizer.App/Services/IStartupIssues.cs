using PcOptimizer.Core.Actions;

namespace PcOptimizer.App.Services;

public interface IStartupIssues
{
    /// <summary>Emplacements illisibles lors de la dernière lecture de la liste de démarrage.</summary>
    IReadOnlyList<ActionIssue> LastIssues { get; }
}
