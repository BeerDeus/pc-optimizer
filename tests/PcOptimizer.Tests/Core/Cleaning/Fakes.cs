using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;

namespace PcOptimizer.Tests.Core.Cleaning;

internal sealed class FakePrograms : IRunningPrograms
{
    public HashSet<string> Running { get; } = [];

    public bool IsRunning(string processName) => Running.Contains(processName);
}

internal sealed class FakeRecycleBin : IRecycleBin
{
    public Dictionary<string, (long Bytes, long Items)> Content { get; } = [];

    public HashSet<string> Refused { get; } = [];

    public IReadOnlyList<RecycleBinUsage> Query() => [.. Content.Select(c => new RecycleBinUsage(c.Key, c.Value.Bytes, c.Value.Items))];

    public List<string> Emptied { get; } = [];

    public void Empty(string root)
    {
        Emptied.Add(root);
        if (Refused.Contains(root))
        {
            throw new IOException("Refus fictif.");
        }

        Content[root] = (0, 0);
    }
}

internal sealed class FakeUpdates : IUpdateActivityReader
{
    public UpdateActivity Activity { get; set; }

    public UpdateActivity ActivityWithoutService { get; set; }

    /// <summary>Appelé à chaque interrogation de Windows Update, interdite une fois son service arrêté.</summary>
    public Action? OnRead { get; set; }

    public UpdateActivity Read()
    {
        OnRead?.Invoke();
        return Activity;
    }

    public UpdateActivity ReadWithoutService() => ActivityWithoutService;
}

internal sealed class FakeServiceController : IServiceController
{
    public Dictionary<string, ServiceRunState> States { get; } = [];

    public List<string> Calls { get; } = [];

    public HashSet<string> RefuseStop { get; } = [];

    public HashSet<string> RefuseStart { get; } = [];

    public Action? OnStop { get; set; }

    public ServiceRunState GetState(string service) => States.GetValueOrDefault(service, ServiceRunState.Missing);

    public void Stop(string service, TimeSpan timeout)
    {
        Calls.Add("stop " + service);
        OnStop?.Invoke();
        if (RefuseStop.Contains(service))
        {
            throw new ServiceControlException("Refus fictif.");
        }

        States[service] = ServiceRunState.Stopped;
    }

    public void EnsureRunning(string service, TimeSpan timeout)
    {
        Calls.Add("start " + service);
        if (RefuseStart.Contains(service))
        {
            throw new ServiceControlException("Refus fictif.");
        }

        States[service] = ServiceRunState.Running;
    }
}

internal sealed class FakePrivileges : IBackupPrivileges
{
    public int Active { get; private set; }

    public List<string> Uses { get; } = [];

    public IDisposable EnableReading() => Enable("lecture");

    public IDisposable EnableDeletion() => Enable("suppression");

    private Scope Enable(string kind)
    {
        Active++;
        Uses.Add(kind);
        return new Scope(this);
    }

    private sealed class Scope(FakePrivileges owner) : IDisposable
    {
        public void Dispose() => owner.Active--;
    }
}

internal sealed class FakeCommands : ISystemCommandRunner
{
    public List<SystemCommand> Commands { get; } = [];

    public int ExitCode { get; set; }

    public IReadOnlyList<string> Output { get; set; } = [];

    public Exception? Error { get; set; }

    public Action<SystemCommand>? OnRun { get; set; }

    public Task<int> RunAsync(SystemCommand command, Action<string>? onLine, CancellationToken cancellationToken)
    {
        Commands.Add(command);
        OnRun?.Invoke(command);
        if (Error is not null)
        {
            return Task.FromException<int>(Error);
        }

        foreach (var line in Output)
        {
            onLine?.Invoke(line);
        }

        return Task.FromResult(ExitCode);
    }
}

internal sealed class FakeHibernation : IHibernationProbe
{
    public HibernationStatus Status { get; set; } = new(true, 8_000, true);

    public HibernationStatus Read() => Status;
}

internal sealed class FakeHistory : IHistoryStore
{
    public List<HistoryEntry> Entries { get; } = [];

    public bool Refuses { get; set; }

    public void Append(HistoryEntry entry)
    {
        if (Refuses)
        {
            throw new IOException("Disque plein fictif.");
        }

        Entries.Add(entry);
    }

    public void MarkUndone(Guid id, DateTimeOffset date) => throw new NotSupportedException();

    public IReadOnlyList<HistoryEntry> Load() => Entries;
}

internal sealed class FakeStorage : IStorageInventory
{
    public HealthState SystemHealth { get; set; } = HealthState.Healthy;

    public HealthState DataHealth { get; set; } = HealthState.Healthy;

    public Queue<long> FreeBytes { get; } = new();

    public bool Fails { get; set; }

    public Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken) => Fails
        ? Task.FromException<StorageSnapshot>(new InvalidOperationException("WMI fictif en panne"))
        : Task.FromResult(new StorageSnapshot(
            [
                new() { Number = 0, Bus = BusKind.Nvme, IsRemovable = false, Health = new() { State = SystemHealth } },
                new() { Number = 1, Bus = BusKind.Sata, IsRemovable = false, Health = new() { State = DataHealth } },
                new() { Number = 2, Bus = BusKind.Usb, IsRemovable = true, Health = new() { State = HealthState.Healthy } },
                new() { Number = 3, Health = new() { State = HealthState.Healthy } },
            ],
            [
                new()
                {
                    Root = @"C:\", Kind = VolumeKind.Fixed, IsSystem = true, DiskNumbers = [0],
                    FreeBytes = FreeBytes.TryDequeue(out var free) ? free : 1000,
                },
                new() { Root = @"D:\", Kind = VolumeKind.Fixed, FreeBytes = 5000, DiskNumbers = [1] },
                new() { Root = @"E:\", Kind = VolumeKind.Fixed, FreeBytes = 5000, DiskNumbers = [2] },
                new() { Root = @"F:\", Kind = VolumeKind.Fixed, FreeBytes = 5000, DiskNumbers = [3] },
            ]));
}

/// <summary>Processus administrateur fictif : répond selon une fonction, sans aucun processus.</summary>
internal sealed class FakeElevatedClient : IElevatedClient
{
    public bool IsElevated => false;

    public List<IReadOnlyList<ElevatedRequest>> Batches { get; } = [];

    public Func<ElevatedRequest, ElevatedResponse> Answer { get; set; } = _ => new() { Status = ElevatedStatus.Succeeded, FreedBytes = 0, IsVerified = true };

    public Task<IReadOnlyList<ElevatedResponse>> SendAsync(
        IReadOnlyList<ElevatedRequest> requests, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        Batches.Add(requests);
        return Task.FromResult<IReadOnlyList<ElevatedResponse>>([.. requests.Select(Answer)]);
    }
}

internal static class Issues
{
    public static string Text(this ExecutionReport report) =>
        string.Join('\n', report.Issues.Select(i => $"{i.Item} | {i.Reason}")) + '\n' + report.Summary + '\n' + report.Verification.Message;
}
