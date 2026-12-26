using PcOptimizer.App.Composition;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Settings;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Services fictifs de l'interface. Ils ne lisent et n'écrivent rien sur le PC.</summary>
internal sealed class FakeServices : ILocalLog, ISettingsStore, IHistoryStore, IStorageInventory, IDiagnosticCollector,
    IVerdictEngine, IReportExporter, IPriorityActionProvider, IElevatedClient, ISystemAppearance, ILocationOpener, IFileDialogs
{
    public FakeServices(FakePc? pc = null) => Pc = pc ?? FakePcs.Healthy;

    public FakePc Pc { get; set; }

    public List<string> Errors { get; } = [];

    public List<string> Opened { get; } = [];

    public List<AppSettings> Saved { get; } = [];

    public AppSettings Initial { get; init; } = new() { ReduceMotion = true };

    public Exception? SaveError { get; set; }

    public Exception? StorageError { get; set; }

    public Exception? CollectError { get; set; }

    public Exception? OpenError { get; set; }

    /// <summary>Si renseigné, l'analyse attend ce signal après avoir publié <see cref="Progress"/>.</summary>
    public TaskCompletionSource? CollectGate { get; set; }

    public OperationProgress Progress { get; set; } = new(0.42, "Lecture de l'état des disques", "Disque 1 sur 2");

    public int CollectCount { get; private set; }

    public int StorageReads { get; private set; }

    public ElevatedStatus ElevatedStatus { get; set; } = ElevatedStatus.Succeeded;

    public DeepDiagnostics? Deep { get; set; } = new() { CpuTemperatureCelsius = 58 };

    public IReadOnlyList<ElevatedRequest> LastRequests { get; private set; } = [];

    public string? SavePath { get; set; }

    public bool IsElevated { get; set; }

    public string DirectoryPath { get; set; } = @"C:\Users\Camille\AppData\Local\PcOptimizer\journaux";

    public bool? AppsUseLightTheme { get; set; } = true;

    public AppServices ToAppServices() => new()
    {
        Log = this,
        Settings = this,
        History = this,
        Storage = this,
        DiagnosticCollector = this,
        VerdictEngine = this,
        ReportExporter = this,
        PriorityActions = this,
        Elevated = this,
        Appearance = this,
        LocationOpener = this,
        FileDialogs = this,
    };

    public void Error(string context, Exception exception) => Errors.Add($"{context} : {exception.Message}");

    AppSettings ISettingsStore.Load() => Initial;

    public void Save(AppSettings settings)
    {
        if (SaveError is not null)
        {
            throw SaveError;
        }

        Saved.Add(settings);
    }

    public Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        StorageReads++;
        return StorageError is null
            ? Task.FromResult(new StorageSnapshot(Pc.Snapshot.Disks, Pc.Snapshot.Volumes))
            : Task.FromException<StorageSnapshot>(StorageError);
    }

    public async Task<DiagnosticSnapshot> CollectAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        CollectCount++;
        progress?.Report(Progress);
        if (CollectGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return CollectError is null ? Pc.Snapshot : throw CollectError;
    }

    public Verdict Evaluate(DiagnosticSnapshot snapshot) => Pc.Verdict;

    public string ToHtml(DiagnosticSnapshot snapshot, Verdict verdict) => "<!doctype html>";

    public string ToJson(DiagnosticSnapshot snapshot, Verdict verdict) => "{}";

    public IReadOnlyList<PriorityActionItem> GetActions(DiagnosticSnapshot snapshot, Verdict verdict) => Pc.Actions;

    public Task<IReadOnlyList<ElevatedResponse>> SendAsync(
        IReadOnlyList<ElevatedRequest> requests, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        LastRequests = requests;
        return Task.FromResult<IReadOnlyList<ElevatedResponse>>(
        [
            .. requests.Select(_ => new ElevatedResponse
            {
                Status = ElevatedStatus,
                DeepDiagnostics = ElevatedStatus is ElevatedStatus.Succeeded or ElevatedStatus.Partial ? Deep : null,
            }),
        ]);
    }

    public void SetTitleBarTheme(nint window, bool dark)
    {
    }

    public void OpenFolder(string directory) => Open(directory);

    public void ShowInFolder(string path) => Open(path);

    public string? PickSavePath(string title, string suggestedName, string filter) => SavePath;

    public void Append(HistoryEntry entry)
    {
    }

    public void MarkUndone(Guid id, DateTimeOffset date)
    {
    }

    IReadOnlyList<HistoryEntry> IHistoryStore.Load() => [];

    private void Open(string path)
    {
        if (OpenError is not null)
        {
            throw OpenError;
        }

        Opened.Add(path);
    }
}
