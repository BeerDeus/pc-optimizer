using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Cleaning;

/// <summary>Systèmes dont dépend <see cref="CleanupService"/>.</summary>
public sealed record CleanupServices
{
    public required CleanupEngine Engine { get; init; }

    public required ICleanupFileSystem Files { get; init; }

    public required ISystemLocationsProvider Locations { get; init; }

    public required IRunningPrograms Programs { get; init; }

    public required IRecycleBin RecycleBin { get; init; }

    public required IUpdateActivityReader Updates { get; init; }

    public required IStorageInventory Storage { get; init; }

    public required IElevatedClient Elevated { get; init; }

    public required IHistoryStore History { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

public sealed class CleanupService : ICleanupService
{
    private const string NeedsAdministrator = "Il faut l'accord administrateur de Windows pour mesurer cette taille.";

    private readonly CleanupServices _services;
    private readonly BrowserCaches _browsers;

    public CleanupService(CleanupServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _browsers = new BrowserCaches(services.Files, services.Locations, services.Programs);
    }

    private string SystemRoot => _services.Locations.Get().SystemDrive;

    public Task<IReadOnlyList<CategoryAnalysis>> AnalyzeAsync(
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<CategoryAnalysis>>(
            () =>
            {
                var results = new List<CategoryAnalysis>();
                foreach (var category in CleanupCatalog.All)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fraction = (double)results.Count / CleanupCatalog.All.Count;
                    var message = "Analyse : " + category.Name;
                    progress?.Report(new(fraction, message));
                    results.Add(Analyze(category, step => progress?.Report(new(fraction, message, step.CurrentPath)), cancellationToken));
                }

                return results;
            },
            cancellationToken);

    public async Task<IReadOnlyList<CategoryAnalysis>> AnalyzeElevatedAsync(
        IReadOnlyList<CategoryAnalysis> current, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(current);
        var responses = await _services.Elevated.SendAsync(
            [new AnalyzeSystemCleanupRequest()], progress, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var response = responses.Count == 1 ? responses[0] : null;
        if (response?.CategoryMeasurements is not { } measurements)
        {
            var note = response?.Status == ElevatedStatus.Declined
                ? "Mesure non faite : l'accord administrateur a été refusé."
                : "La mesure en administrateur n'a pas abouti. " + response?.Message;
            return [.. current.Select(a => a.Availability == CategoryAvailability.SizeUnknown ? a with { Note = note.Trim() } : a)];
        }

        return
        [
            .. current.Select(a => ElevatedCategories.Allowed.Contains(a.Category.Id)
                && measurements.TryGetValue(a.Category.Id, out var measurement) ? Merge(a, measurement) : a),
        ];
    }

    public async Task<Simulation<CleanupPlan>> SimulateAsync(
        IReadOnlyList<CategoryAnalysis> selected, bool createRestorePoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selected);

        // La description vient du catalogue et non de l'appelant : risque et réversibilité affichés sont toujours les vrais.
        // Une catégorie vide est écartée : inutile, par exemple, de mettre Windows Update en pause pour rien.
        var chosen = selected
            .Where(a => a.Availability != CategoryAvailability.Empty)
            .DistinctBy(a => a.Category.Id)
            .Select(a => a with { Category = CleanupCatalog.Get(a.Category.Id) })
            .OrderBy(a => a.Category.Id)
            .ToList();
        var storage = await ReadStorageAsync(cancellationToken).ConfigureAwait(false);
        var blockers = new List<string>();
        var warnings = new List<string>();
        AddHealth(storage, chosen, blockers, warnings);
        AddAvailability(chosen, blockers, warnings);

        var categories = chosen.Select(a => a.Category).ToList();
        var known = chosen.Where(a => a.EstimatedBytes is not null).ToList();
        if (known.Count > 0 && known.Count < chosen.Count)
        {
            warnings.Add("Une partie des tailles est inconnue : elle n'est pas comptée dans le gain estimé.");
        }

        var recap = new ActionRecap
        {
            Title = "Nettoyer la sélection",
            Description = "PC Optimizer va supprimer les éléments suivants. Tout ce qui sert encore ou paraît douteux est laissé en place.",
            Lines =
            [
                .. createRestorePoint
                    ? [new RecapLine("Point de restauration", "Créé avant de commencer. " + RestorePointCreator.Scope)]
                    : Array.Empty<RecapLine>(),
                .. chosen.Select(a => new RecapLine(a.Category.Name, Format.Size(a.EstimatedBytes), a.Category.Risk)),
            ],
            EstimatedGainBytes = known.Count == 0 ? null : known.Sum(a => a.EstimatedBytes ?? 0),
            Risk = categories.Select(c => c.Risk).DefaultIfEmpty().Max(),
            Reversibility = categories.Select(c => c.Reversibility).DefaultIfEmpty(Reversibility.Regenerated).Max(),
            RequiresElevation = createRestorePoint || categories.Exists(c => c.RequiresElevation),
            SuggestRestorePoint = categories.Exists(c => c.SuggestRestorePoint),
            Warnings = warnings,
            Blockers = blockers,
        };
        return new(new CleanupPlan(chosen, createRestorePoint), recap, _services.Time);
    }

    public Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<CleanupPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var content = plan.Consume();

        // Le jeton n'est pas passé à Task.Run : une fois lancé, le nettoyage rend toujours un compte rendu.
        return Task.Run(() => ExecuteAsync(plan.Recap.Title, content, progress, cancellationToken), CancellationToken.None);
    }

    private async Task<ExecutionReport> ExecuteAsync(
        string title, CleanupPlan plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var startedAt = _services.Time.GetUtcNow();
        var freeBefore = await ReadFreeSpaceAsync().ConfigureAwait(false);
        var results = new List<CategoryResult>();
        var system = plan.Categories.Where(a => a.Category.RequiresElevation).ToList();
        var user = plan.Categories.Where(a => !a.Category.RequiresElevation).ToList();
        var total = plan.Categories.Count + (plan.CreateRestorePoint ? 1 : 0);
        var elevatedCount = system.Count + (plan.CreateRestorePoint ? 1 : 0);
        string? restorePointMessage = null;

        // Partie système d'abord : la fenêtre d'accord apparaît juste après le clic, pas au milieu du nettoyage.
        if (elevatedCount > 0)
        {
            restorePointMessage = await CleanSystemAsync(
                plan.CreateRestorePoint,
                system,
                Scale(progress, 0, (double)elevatedCount / total),
                results,
                cancellationToken).ConfigureAwait(false);
        }

        foreach (var analysis in user)
        {
            var name = analysis.Category.Name;
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new(name) { IsCancelled = true });
                continue;
            }

            var fraction = (double)results.Count / total;
            progress?.Report(new(fraction, "Nettoyage : " + name));
            results.Add(CleanUser(
                analysis,
                step => progress?.Report(new(fraction, $"Nettoyage : {name} ({Format.Size(step.Bytes)})", step.CurrentPath)),
                cancellationToken));
        }

        progress?.Report(new(null, "Vérification"));
        var freeAfter = await ReadFreeSpaceAsync().ConfigureAwait(false);
        var report = BuildReport(title, startedAt, results, restorePointMessage, freeBefore, freeAfter);
        return HistoryRecorder.Record(_services.History, report, HistoryKind.Cleanup, null, freeBefore, freeAfter);
    }

    private CategoryAnalysis Analyze(CleanupCategory category, Action<CleanupStep> step, CancellationToken cancellationToken)
    {
        try
        {
            return category.Id switch
            {
                CleanupCategoryId.BrowserCache => AnalyzeBrowsers(category, step, cancellationToken),
                CleanupCategoryId.RecycleBin => AnalyzeRecycleBin(category),
                CleanupCategoryId.WindowsOld => _services.Files.Find(SystemRoot.TrimEnd('\\') + @"\Windows.old") is null
                    ? Empty(category)
                    : Unknown(category),
                CleanupCategoryId.ComponentStore => Unknown(category),
                _ => AnalyzeFiles(category, step, cancellationToken),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return category.RequiresElevation ? Unknown(category) : new()
            {
                Category = category,
                Availability = CategoryAvailability.Blocked,
                Note = "Windows a refusé la lecture de ces fichiers.",
            };
        }
    }

    private CategoryAnalysis AnalyzeFiles(CleanupCategory category, Action<CleanupStep> step, CancellationToken cancellationToken)
    {
        var measure = _services.Engine.Measure(category.Id, null, step, cancellationToken);
        if (category.RequiresElevation && measure.IsIncomplete)
        {
            return Unknown(category);
        }

        var analysis = FromMeasure(category, measure);
        if (category.Id == CleanupCategoryId.WindowsUpdateCache && analysis.Availability == CategoryAvailability.Available
            && WindowsUpdateCleaner.BlockingReason(_services.Updates.Read()) is { } reason)
        {
            return analysis with { Availability = CategoryAvailability.Blocked, Note = reason };
        }

        return category.Id == CleanupCategoryId.Thumbnails && analysis.Availability == CategoryAvailability.Available
            ? analysis with { Note = "Windows en garde souvent une partie ouverte : elle sera laissée en place." }
            : analysis;
    }

    private CategoryAnalysis AnalyzeBrowsers(CleanupCategory category, Action<CleanupStep> step, CancellationToken cancellationToken)
    {
        var installed = _browsers.Find();
        var open = installed.Where(_browsers.IsOpen).ToList();
        var closed = installed.Except(open).ToList();
        var note = open.Count == 0 ? null : DescribeOpen(open);
        var analysis = closed.Count == 0
            ? Empty(category)
            : FromMeasure(category, _services.Engine.Measure(
                category.Id, [.. closed.SelectMany(b => b.Targets)], step, cancellationToken));
        return analysis.Availability == CategoryAvailability.Empty && open.Count > 0
            ? analysis with { Availability = CategoryAvailability.Blocked, EstimatedBytes = null, ItemCount = null, Note = note }
            : analysis with { Note = note ?? analysis.Note };
    }

    private CategoryAnalysis AnalyzeRecycleBin(CleanupCategory category)
    {
        var usage = _services.RecycleBin.Query().Where(u => u.Items > 0).ToList();
        return usage.Count == 0 ? Empty(category) : new()
        {
            Category = category,
            Availability = CategoryAvailability.Available,
            EstimatedBytes = usage.Sum(u => u.Bytes),
            ItemCount = (int)Math.Min(int.MaxValue, usage.Sum(u => u.Items)),
            Note = usage.Count > 1
                ? string.Join(", ", usage.Select(u => $"{u.Root.TrimEnd('\\')} {Format.Size(u.Bytes)}"))
                : null,
        };
    }

    private static CategoryAnalysis FromMeasure(CleanupCategory category, CleanupMeasure measure) => new()
    {
        Category = category,
        Availability = measure.Files == 0 ? CategoryAvailability.Empty : CategoryAvailability.Available,
        EstimatedBytes = measure.Bytes,
        ItemCount = measure.Files,
        LargestItems = measure.LargestItems,
        Note = measure.Skipped.ContainsKey(SkipReason.Relocated) ? SkipReasons.Describe(SkipReason.Relocated)
            : measure.IsIncomplete ? "Une partie de ces fichiers n'a pas pu être lue et n'est pas comptée."
            : null,
    };

    private static CategoryAnalysis Merge(CategoryAnalysis analysis, CategoryMeasurement measurement) => analysis with
    {
        Availability = measurement.IsBlocked ? CategoryAvailability.Blocked : measurement.Bytes switch
        {
            null => CategoryAvailability.SizeUnknown,

            // Des fichiers vides ou partagés ne libèrent rien mais restent à nettoyer.
            0 when measurement.Files is null or 0 => CategoryAvailability.Empty,
            _ => CategoryAvailability.Available,
        },
        EstimatedBytes = measurement.Bytes,
        ItemCount = measurement.Files,
        Note = measurement.Note,
        PersonalFileCount = measurement.PersonalFileCount,
        PersonalFileBytes = measurement.PersonalFileBytes,
    };

    private static CategoryAnalysis Empty(CleanupCategory category) =>
        new() { Category = category, Availability = CategoryAvailability.Empty, EstimatedBytes = 0, ItemCount = 0 };

    private static CategoryAnalysis Unknown(CleanupCategory category) =>
        new() { Category = category, Availability = CategoryAvailability.SizeUnknown, Note = NeedsAdministrator };

    private static string DescribeOpen(List<BrowserCaches.InstalledBrowser> open)
    {
        var names = string.Join(" et ", open.Select(b => b.Definition.Name));
        return open.Count > 1
            ? $"{names} sont ouverts, parfois en arrière-plan : fermez-les pour vider leur cache."
            : $"{names} est ouvert, parfois en arrière-plan : fermez-le pour vider son cache.";
    }

    private void AddHealth(StorageSnapshot? storage, List<CategoryAnalysis> chosen, List<string> blockers, List<string> warnings)
    {
        var volume = storage?.FindVolume(SystemRoot);
        switch (volume is null ? HealthState.Unknown : storage!.HealthOf(volume))
        {
            case HealthState.Unhealthy:
                blockers.Add("Le disque de Windows annonce une panne. N'y touchez plus : sauvegardez d'abord vos fichiers sur un autre disque.");
                break;
            case HealthState.Warning:
                warnings.Add("Le disque de Windows montre des signes d'usure. Sauvegardez vos fichiers importants avant de continuer.");
                break;
            case HealthState.Unknown:
                warnings.Add("L'état de santé du disque de Windows est inconnu. Si vous n'avez pas de sauvegarde récente, faites-en une avant.");
                break;
            default:
                break;
        }

        if (storage is not null && chosen.Exists(a => a.Category.Id == CleanupCategoryId.RecycleBin))
        {
            blockers.AddRange(storage.Volumes
                .Where(v => v.Kind == VolumeKind.Fixed && v != volume && storage.HealthOf(v) == HealthState.Unhealthy)
                .Select(v => $"Le disque {v.Root.TrimEnd('\\')} annonce une panne : décochez la Corbeille et sauvegardez ses fichiers."));
        }
    }

    private static void AddAvailability(List<CategoryAnalysis> chosen, List<string> blockers, List<string> warnings)
    {
        if (chosen.Count == 0)
        {
            blockers.Add("Il n'y a rien à nettoyer dans cette sélection.");
        }

        foreach (var analysis in chosen)
        {
            var name = analysis.Category.Name;
            if (analysis.Availability == CategoryAvailability.Blocked)
            {
                blockers.Add($"{name} : {analysis.Note ?? "momentanément impossible."}");
            }
            else if (analysis.Category.Id == CleanupCategoryId.WindowsOld)
            {
                if (analysis.PersonalFileCount is not { } personal)
                {
                    blockers.Add($"{name} : mesurez d'abord cette catégorie en administrateur, pour savoir si elle contient d'anciens fichiers personnels.");
                }
                else if (personal > 0)
                {
                    warnings.Add(WindowsOldCleaner.Describe(personal, analysis.PersonalFileBytes));
                }

                warnings.Add("Vous ne pourrez plus revenir à la version précédente de Windows.");
            }
            else if (analysis is { Category.Id: CleanupCategoryId.BrowserCache, Note: { } note })
            {
                warnings.Add(note);
            }
            else if (analysis.Category.Id == CleanupCategoryId.ComponentStore)
            {
                warnings.Add("Les anciennes mises à jour de Windows ne pourront plus être désinstallées. Cela peut durer plus de dix minutes.");
            }
        }
    }

    /// <returns>Message sur le point de restauration, ou <c>null</c> s'il n'a pas été demandé.</returns>
    private async Task<string?> CleanSystemAsync(
        bool createRestorePoint,
        List<CategoryAnalysis> categories,
        IProgress<OperationProgress>? progress,
        List<CategoryResult> results,
        CancellationToken cancellationToken)
    {
        List<ElevatedRequest> requests =
        [
            .. createRestorePoint ? [new CreateRestorePointRequest()] : Array.Empty<ElevatedRequest>(),
            .. categories.Select(a => new CleanSystemCategoryRequest(a.Category.Id) { AcknowledgedPersonalFiles = a.PersonalFileCount }),
        ];
        var responses = await _services.Elevated.SendAsync(requests, progress, cancellationToken).ConfigureAwait(false);
        if (responses.Count != requests.Count)
        {
            responses = ElevatedClientSession.All(requests, ElevatedStatus.Failed, "Réponse inattendue du processus administrateur.");
        }

        string? message = null;
        if (createRestorePoint)
        {
            message = responses[0].Message;
            results.Add(CategoryResult.From("Point de restauration", responses[0]) with { IsRestorePoint = true });
        }

        var offset = createRestorePoint ? 1 : 0;
        for (var i = 0; i < categories.Count; i++)
        {
            results.Add(CategoryResult.From(categories[i].Category.Name, responses[i + offset]));
        }

        return message;
    }

    private CategoryResult CleanUser(CategoryAnalysis analysis, Action<CleanupStep> step, CancellationToken cancellationToken)
    {
        var category = analysis.Category;
        try
        {
            return category.Id switch
            {
                CleanupCategoryId.RecycleBin => EmptyRecycleBin(analysis),
                CleanupCategoryId.BrowserCache => CleanBrowsers(category, step, cancellationToken),
                _ => CategoryResult.From(category.Name, _services.Engine.Clean(category.Id, null, step, cancellationToken)),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(category.Name) { IsFailed = true, Issues = [new(category.Name, "Interrompu par une erreur de Windows. " + e.Message)] };
        }
    }

    private CategoryResult CleanBrowsers(CleanupCategory category, Action<CleanupStep> step, CancellationToken cancellationToken)
    {
        var result = new CategoryResult(category.Name) { IsVerified = true };
        foreach (var browser in _browsers.Find())
        {
            // Revérifié juste avant chaque navigateur : il a pu être rouvert depuis l'analyse.
            if (_browsers.IsOpen(browser))
            {
                result = result with
                {
                    Issues = [.. result.Issues, new(browser.Definition.Name, "Navigateur ouvert : son cache est laissé en place.")],
                };
                continue;
            }

            var part = CategoryResult.From(
                "Cache de " + browser.Definition.Name,
                _services.Engine.Clean(category.Id, browser.Targets, step, cancellationToken));
            result = result with
            {
                Freed = (result.Freed ?? 0) + part.Freed,
                Processed = result.Processed + part.Processed,
                Issues = [.. result.Issues, .. part.Issues],
                IsCancelled = part.IsCancelled,
                IsVerified = result.IsVerified == true ? part.IsVerified : result.IsVerified,
            };
            if (part.IsCancelled)
            {
                break;
            }
        }

        return result;
    }

    private CategoryResult EmptyRecycleBin(CategoryAnalysis analysis)
    {
        var name = analysis.Category.Name;
        var before = _services.RecycleBin.Query();

        // Définitif : ce qui a été jeté après le récapitulatif n'a jamais été confirmé.
        if (before.Sum(u => u.Items) > (analysis.ItemCount ?? 0) || before.Sum(u => u.Bytes) > (analysis.EstimatedBytes ?? 0))
        {
            return new(name)
            {
                IsFailed = true,
                Issues = [new(name, "Son contenu a changé depuis l'analyse : elle n'a pas été vidée. Relancez l'analyse.")],
            };
        }

        var issues = new List<ActionIssue>();
        foreach (var usage in before.Where(u => u.Items > 0))
        {
            try
            {
                _services.RecycleBin.Empty(usage.Root);
            }
            catch (IOException e)
            {
                issues.Add(new($"{name} ({usage.Root.TrimEnd('\\')})", "Windows n'a pas pu la vider entièrement. " + e.Message));
            }
        }

        var after = _services.RecycleBin.Query();
        return new(name)
        {
            Freed = Math.Max(0, before.Sum(u => u.Bytes) - after.Sum(u => u.Bytes)),
            Processed = (int)Math.Clamp(before.Sum(u => u.Items) - after.Sum(u => u.Items), 0, int.MaxValue),
            Issues = issues,
            IsVerified = after.Sum(u => u.Items) == 0,
        };
    }

    private ExecutionReport BuildReport(
        string title,
        DateTimeOffset startedAt,
        List<CategoryResult> results,
        string? restorePointMessage,
        IReadOnlyDictionary<string, long>? freeBefore,
        IReadOnlyDictionary<string, long>? freeAfter)
    {
        var categories = results.Where(r => !r.IsRestorePoint).ToList();
        var measured = categories.Where(r => r.Freed is not null).ToList();
        long? freed = measured.Count == 0 ? null : measured.Sum(r => r.Freed ?? 0);
        var outcome = Outcome(results);
        var summary = new List<string>
        {
            freed is > 0 ? $"{Format.Size(freed)} libérés."
                : categories.Exists(r => r is { IsDone: true, Freed: null }) ? "Nettoyage terminé ; l'espace gagné n'est pas mesurable séparément."
                : "Aucun espace libéré.",
        };
        if (outcome == ActionOutcome.Cancelled)
        {
            summary.Add("Vous avez interrompu le nettoyage : ce qui était déjà supprimé ne revient pas.");
        }

        if (results.Exists(r => r.IsDeclined))
        {
            summary.Add("L'accord administrateur a été refusé : la partie réservée à Windows n'a pas été touchée.");
        }

        summary.AddRange(results.Where(r => r.Message is not null && !r.IsRestorePoint).Select(r => r.Message!).Distinct());
        if (restorePointMessage is not null && !results.Exists(r => r.IsDeclined))
        {
            summary.Add(restorePointMessage);
        }

        return new()
        {
            Title = title,
            Outcome = outcome,
            Summary = string.Join(" ", summary),
            FreedBytes = freed,
            ProcessedCount = categories.Sum(r => r.Processed),
            Issues = [.. results.SelectMany(r => r.Issues)],
            Verification = Verify(categories, freeBefore, freeAfter),
            StartedAt = startedAt,
            FinishedAt = _services.Time.GetUtcNow(),
        };
    }

    private static ActionOutcome Outcome(List<CategoryResult> results)
    {
        if (results.Exists(r => r.IsCancelled))
        {
            return ActionOutcome.Cancelled;
        }

        if (!results.Exists(r => r.IsDone && !r.IsRestorePoint))
        {
            return ActionOutcome.Failed;
        }

        return results.Exists(r => !r.IsDone || r.Issues.Count > 0 || r.IsVerified == false) ? ActionOutcome.Partial : ActionOutcome.Succeeded;
    }

    private VerificationResult Verify(
        List<CategoryResult> categories, IReadOnlyDictionary<string, long>? freeBefore, IReadOnlyDictionary<string, long>? freeAfter)
    {
        var drive = SystemRoot.TrimEnd('\\');
        var space = freeBefore is not null && freeAfter is not null
            && freeBefore.TryGetValue(SystemRoot, out var before) && freeAfter.TryGetValue(SystemRoot, out var after)
            ? $" Espace libre sur {drive} : {Format.Size(before)} avant, {Format.Size(after)} après."
            : string.Empty;
        var done = categories.Where(r => r.IsDone).ToList();
        if (done.Count == 0 || done.Exists(r => r.IsVerified is null))
        {
            return new(VerificationState.NotVerifiable, "Une partie du résultat n'a pas pu être contrôlée." + space);
        }

        return done.Exists(r => r.IsVerified == false)
            ? new(VerificationState.Mismatch, "Après une nouvelle mesure, il reste plus d'éléments que prévu." + space)
            : new(VerificationState.Verified, "Nouvelle mesure faite : il ne reste que les éléments signalés." + space);
    }

    private async Task<StorageSnapshot?> ReadStorageAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => _services.Storage.ReadAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Lecture impossible = santé inconnue, ce qui est annoncé dans le récapitulatif.
            return null;
        }
    }

    private async Task<IReadOnlyDictionary<string, long>?> ReadFreeSpaceAsync() =>
        (await ReadStorageAsync(CancellationToken.None).ConfigureAwait(false))?.Volumes
            .Where(v => v is { Kind: VolumeKind.Fixed, FreeBytes: not null })
            .DistinctBy(v => v.Root, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(v => v.Root, v => v.FreeBytes!.Value, StringComparer.OrdinalIgnoreCase);

    private static IProgress<OperationProgress>? Scale(IProgress<OperationProgress>? progress, double start, double share) =>
        progress is null ? null : new ScaledProgress(progress, start, share);

    private sealed class ScaledProgress(IProgress<OperationProgress> inner, double start, double share) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) =>
            inner.Report(value with { Fraction = value.Fraction is { } fraction ? start + (fraction * share) : null });
    }

    private sealed record CategoryResult(string Name)
    {
        public long? Freed { get; init; }

        public int Processed { get; init; }

        public IReadOnlyList<ActionIssue> Issues { get; init; } = [];

        public string? Message { get; init; }

        public bool IsCancelled { get; init; }

        public bool IsFailed { get; init; }

        public bool IsDeclined { get; init; }

        public bool IsRestorePoint { get; init; }

        public bool? IsVerified { get; init; }

        public bool IsDone => !IsCancelled && !IsFailed;

        public static CategoryResult From(string name, CleanupRun run) => new(name)
        {
            Freed = run.FreedBytes,
            Processed = run.DeletedFiles,
            Issues = SkipReasons.ToIssues(name, run.Skipped),
            IsCancelled = run.IsCancelled,
            IsVerified = run.IsVerified,
        };

        public static CategoryResult From(string name, ElevatedResponse response)
        {
            var failed = response.Status is ElevatedStatus.Failed or ElevatedStatus.Declined;
            var reason = response.Status == ElevatedStatus.Declined
                ? "Non fait : l'accord administrateur a été refusé."
                : response.Message ?? "Windows n'a pas permis cette action.";
            return new(name)
            {
                Freed = response.FreedBytes,
                Processed = response.ProcessedCount,
                Issues = failed ? [new(name, reason), .. response.Issues] : response.Issues,
                Message = failed ? null : response.Message,
                IsCancelled = response.Status == ElevatedStatus.Cancelled,
                IsFailed = failed,
                IsDeclined = response.Status == ElevatedStatus.Declined,
                IsVerified = response.IsVerified,
            };
        }
    }
}
