using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.App.Composition;

/// <summary>Garde les emplacements illisibles de chaque lecture, que le contrat de Core ne transporte pas.</summary>
internal sealed class StartupInventoryWithIssues(WindowsStartupInventory inventory) : IStartupInventory, IStartupIssues
{
    private volatile IReadOnlyList<ActionIssue> _issues = [];

    public IReadOnlyList<ActionIssue> LastIssues => _issues;

    public async Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken)
    {
        var snapshot = await inventory.ReadAsync(cancellationToken).ConfigureAwait(false);
        _issues = snapshot.Issues;
        return snapshot.Entries;
    }
}
