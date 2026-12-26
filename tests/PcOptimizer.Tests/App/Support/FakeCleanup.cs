using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Nettoyage fictif : tailles inventées, aucune suppression.</summary>
internal sealed class FakeCleanup : ICleanupService, IHibernationService
{
    private const long Mo = 1024L * 1024;
    private const long Go = 1024 * Mo;

    public Exception? Error { get; set; }

    public TaskCompletionSource? Gate { get; set; }

    public int PersonalFiles { get; set; } = 214;

    public IReadOnlyList<string> Blockers { get; set; } = [];

    public HibernationStatus Status { get; set; } = new(true, 1640 * Mo, true);

    public int AnalysisCount { get; private set; }

    public List<CleanupPlan> Executed { get; } = [];

    public List<bool> SimulatedRestorePoints { get; } = [];

    public async Task<IReadOnlyList<CategoryAnalysis>> AnalyzeAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        AnalysisCount++;
        progress?.Report(new OperationProgress(0.375, "Analyse : Cache des navigateurs", @"C:\Users\Camille\AppData\Local\Google\Chrome\User Data"));
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Error is null ? Before : throw Error;
    }

    public Task<IReadOnlyList<CategoryAnalysis>> AnalyzeElevatedAsync(
        IReadOnlyList<CategoryAnalysis> current, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CategoryAnalysis>>(
        [
            .. current.Select(a => a.Category.Id switch
            {
                CleanupCategoryId.WindowsTemp => Available(a.Category.Id, 380 * Mo, 1204),
                CleanupCategoryId.WindowsOld => Available(a.Category.Id, 16 * Go, 98_412) with { PersonalFileCount = PersonalFiles, PersonalFileBytes = 3 * Go },
                CleanupCategoryId.ComponentStore => Available(a.Category.Id, 2 * Go, null),
                _ => a,
            }),
        ]);

    public Task<Simulation<CleanupPlan>> SimulateAsync(IReadOnlyList<CategoryAnalysis> selected, bool createRestorePoint, CancellationToken cancellationToken)
    {
        SimulatedRestorePoints.Add(createRestorePoint);
        var categories = selected.Select(a => a.Category).ToList();
        return Task.FromResult(new Simulation<CleanupPlan>(new CleanupPlan(selected, createRestorePoint), new ActionRecap
        {
            Title = "Nettoyer la sélection",
            Description = "PC Optimizer va supprimer les éléments suivants. Tout ce qui sert encore ou paraît douteux est laissé en place.",
            Lines = [.. selected.Select(a => new RecapLine(a.Category.Name, Format.Size(a.EstimatedBytes), a.Category.Risk))],
            EstimatedGainBytes = selected.Sum(a => a.EstimatedBytes ?? 0),
            Risk = categories.Max(c => c.Risk),
            Reversibility = categories.Max(c => c.Reversibility),
            RequiresElevation = categories.Exists(c => c.RequiresElevation),
            SuggestRestorePoint = categories.Exists(c => c.SuggestRestorePoint),
            Blockers = Blockers,
        }));
    }

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<CleanupPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        Executed.Add(plan.Consume());
        return Task.FromResult(Done("Nettoyer la sélection"));
    }

    public Task<HibernationStatus> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Status);

    public Simulation<HibernationPlan> Simulate(HibernationStatus status, bool enable) => new(new HibernationPlan(enable), new ActionRecap
    {
        Title = enable ? "Réactiver la mise en veille prolongée" : "Désactiver la mise en veille prolongée",
        Description = "Réglage de Windows.",
        EstimatedGainBytes = enable ? null : status.FileSizeBytes,
    });

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<HibernationPlan> plan, CancellationToken cancellationToken)
    {
        var enable = plan.Consume().Enable;
        Status = Status with { IsEnabled = enable, FileSizeBytes = enable ? 1640 * Mo : 0 };
        return Task.FromResult(Done("Mise en veille prolongée"));
    }

    private static IReadOnlyList<CategoryAnalysis> Before { get; } =
    [
        Available(CleanupCategoryId.UserTemp, 1946 * Mo, 2318) with
        {
            LargestItems =
            [
                new(@"C:\Users\Camille\AppData\Local\Temp\installation-pilote-imprimante.msi", 512 * Mo, new DateTimeOffset(2024, 5, 2, 0, 0, 0, TimeSpan.Zero)),
                new(@"C:\Users\Camille\AppData\Local\Temp\video-export.tmp", 318 * Mo, new DateTimeOffset(2025, 1, 9, 0, 0, 0, TimeSpan.Zero)),
            ],
        },
        Unknown(CleanupCategoryId.WindowsTemp),
        Available(CleanupCategoryId.BrowserCache, 1310 * Mo, 18_402) with { Note = "Chrome est ouvert, parfois en arrière-plan : fermez-le pour vider son cache." },
        Available(CleanupCategoryId.Thumbnails, 96 * Mo, 14),
        new() { Category = CleanupCatalog.Get(CleanupCategoryId.WindowsUpdateCache), Availability = CategoryAvailability.Blocked, EstimatedBytes = 640 * Mo, Note = "Une mise à jour de Windows est en cours. Réessayez quand elle sera terminée." },
        Available(CleanupCategoryId.RecycleBin, 1126 * Mo, 48),
        Unknown(CleanupCategoryId.WindowsOld),
        Unknown(CleanupCategoryId.ComponentStore),
    ];

    private static CategoryAnalysis Available(CleanupCategoryId id, long bytes, int? count) =>
        new() { Category = CleanupCatalog.Get(id), Availability = CategoryAvailability.Available, EstimatedBytes = bytes, ItemCount = count };

    private static CategoryAnalysis Unknown(CleanupCategoryId id) => new()
    {
        Category = CleanupCatalog.Get(id),
        Availability = CategoryAvailability.SizeUnknown,
        Note = "Il faut l'accord administrateur de Windows pour mesurer cette taille.",
    };

    private static ExecutionReport Done(string title) => new()
    {
        Title = title,
        Outcome = ActionOutcome.Succeeded,
        Summary = "Terminé.",
        Verification = new(VerificationState.Verified, "Vérifié."),
    };
}
