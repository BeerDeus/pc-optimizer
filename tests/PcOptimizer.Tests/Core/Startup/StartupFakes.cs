using System.IO;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.Core.Startup;

/// <summary>Registre de démarrage fictif : inventaire et écriture partagent le même état.</summary>
internal sealed class FakeStartup : IStartupInventory, IStartupWriter
{
    public List<StartupEntry> Entries { get; } = [];

    public List<string> Writes { get; } = [];

    public Exception? WriteError { get; set; }

    public bool IgnoresWrites { get; set; }

    public int Reads { get; private set; }

    /// <summary>À partir de cette lecture (1 = la première), l'inventaire échoue.</summary>
    public int? FailsFromRead { get; set; }

    public Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ++Reads >= FailsFromRead
            ? throw new IOException("registre illisible")
            : Task.FromResult<IReadOnlyList<StartupEntry>>([.. Entries]);
    }

    public void SetEnabled(StartupEntry entry, bool enabled)
    {
        Writes.Add($"{entry.Id}={enabled}");
        if (WriteError is not null)
        {
            throw WriteError;
        }

        Apply(entry.Id, enabled);
    }

    public void Apply(string id, bool enabled)
    {
        var index = Entries.FindIndex(e => e.Id == id);
        if (!IgnoresWrites && index >= 0)
        {
            Entries[index] = Entries[index] with { IsEnabled = enabled };
        }
    }
}

internal sealed class FakeElevated(FakeStartup startup) : IElevatedClient
{
    public bool IsElevated { get; set; }

    public ElevatedStatus Status { get; set; } = ElevatedStatus.Succeeded;

    public Exception? Error { get; set; }

    public List<ElevatedRequest> Requests { get; } = [];

    /// <summary>Action exécutée pendant l'appel, avant la réponse.</summary>
    public Action? During { get; set; }

    public Task<IReadOnlyList<ElevatedResponse>> SendAsync(
        IReadOnlyList<ElevatedRequest> requests, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        Requests.AddRange(requests);
        if (Status == ElevatedStatus.Succeeded)
        {
            foreach (var request in requests.OfType<SetMachineStartupEntryRequest>())
            {
                startup.Apply(request.EntryId, request.Enabled);
            }
        }

        During?.Invoke();
        if (Error is not null)
        {
            throw Error;
        }

        return Task.FromResult<IReadOnlyList<ElevatedResponse>>(
            [.. requests.Select(_ => new ElevatedResponse { Status = Status, Message = "détail" })]);
    }
}
