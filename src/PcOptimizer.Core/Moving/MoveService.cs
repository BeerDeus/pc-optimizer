using System.Globalization;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Tout ce dont le déplacement a besoin.</summary>
public sealed record MoveDependencies
{
    public required IPathGuard Guard { get; init; }

    public required IPathResolver Resolver { get; init; }

    public required IMoveFileSystem Files { get; init; }

    public required IMoveJournalStorage Journals { get; init; }

    public required IKnownFolderService KnownFolders { get; init; }

    public required IOneDriveDetector OneDrive { get; init; }

    public required IGameDetector Games { get; init; }

    public required IStorageInventory Storage { get; init; }

    public required IFileUserInspector FileUsers { get; init; }

    public required IHistoryStore History { get; init; }

    public MovePolicy Policy { get; init; } = MovePolicy.Default;

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// Point d'entrée du déplacement. Un échec laisse le déplacement ouvert (Reprendre ou Annuler) ; une annulation par
/// l'utilisateur pendant la copie nettoie tout de suite ; dans tous les cas les originaux sont intacts.
/// </summary>
public sealed class MoveService(MoveDependencies dependencies) : IMoveService
{
    private const string OriginalsSafe = "Vos fichiers d'origine sont intacts.";

    private readonly IMoveFileSystem _files = dependencies.Files;
    private readonly IMoveJournalStorage _journals = dependencies.Journals;
    private readonly TimeProvider _time = dependencies.Time;

    public IReadOnlyList<KnownFolder> ListKnownFolders() =>
        KnownFolderRules.Annotate(dependencies.KnownFolders.List(), dependencies.OneDrive, dependencies.Guard);

    public Task<IReadOnlyList<MoveTarget>> ListTargetsAsync(string sourcePath, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<MoveTarget>>(
            async () =>
            {
                var snapshot = await dependencies.Storage.ReadAsync(cancellationToken).ConfigureAwait(false);
                var source = snapshot.FindVolume(dependencies.Resolver.Resolve(sourcePath) ?? sourcePath);
                return
                [
                    .. snapshot.Volumes
                        .Where(v => source is null || !string.Equals(v.Root, source.Root, StringComparison.OrdinalIgnoreCase))
                        .Select(v => new MoveTarget(
                            v,
                            snapshot.Disks.FirstOrDefault(d => v.DiskNumbers.Contains(d.Number)),
                            MoveTargetAssessor.Assess(snapshot, source, v, KindOf(sourcePath), dependencies.Policy))),
                ];
            },
            cancellationToken);

    public Task<Simulation<MovePlan>> SimulateAsync(
        MoveRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(
            async () =>
            {
                var planner = new MovePlanner(
                    dependencies.Guard, dependencies.Resolver, _files, dependencies.KnownFolders, dependencies.OneDrive,
                    dependencies.Games, dependencies.Storage, dependencies.FileUsers, dependencies.Policy);
                IReadOnlyList<MoveJob>? openJobs = null;
                try
                {
                    openJobs = LoadOpenJobs();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Le planificateur bloque : sans cette liste, deux déplacements pourraient se marcher dessus.
                }

                var (plan, recap) = await planner.PlanAsync(request, openJobs, progress, cancellationToken).ConfigureAwait(false);
                return new Simulation<MovePlan>(plan, recap, _time);
            },
            cancellationToken);
    }

    public Task<ExecutionReport> ExecuteAsync(
        ConfirmedPlan<MovePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var move = plan.Consume();
        return Task.Run(
            async () =>
            {
                var run = new Run(Title(move, "Déplacement"), _time.GetUtcNow(), FreeSpace(move));
                MoveJournal journal;
                try
                {
                    if (await HealthProblemAsync(move, cancellationToken).ConfigureAwait(false) is { } unhealthy)
                    {
                        return Refused(run, unhealthy);
                    }

                    // Contrôle et création sous le même verrou : deux instances ne peuvent pas ouvrir le même déplacement.
                    using (_journals.LockAdmission())
                    {
                        if (LoadOpenJobs().Any(j => MovePlanner.Overlaps(j, move.SourcePath) || MovePlanner.Overlaps(j, move.DestinationPath)))
                        {
                            return Refused(run, "Un autre déplacement concerne déjà cet emplacement.");
                        }

                        journal = MoveJournal.Create(_journals, move, _time);
                    }
                }
                catch (OperationCanceledException)
                {
                    return Refused(run, "annulé avant de commencer.", ActionOutcome.Cancelled);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Refused(run, e.Message);
                }

                using (journal)
                {
                    return Forward(journal, run, resuming: false, progress, cancellationToken);
                }
            },
            CancellationToken.None);
    }

    public Task<IReadOnlyList<MoveJob>> ListOpenJobsAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<MoveJob>>(LoadOpenJobs, cancellationToken);

    public Task<ExecutionReport> ResumeAsync(
        Guid jobId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        WithJobAsync(jobId, "Reprise du déplacement", async (journal, run) =>
        {
            var state = journal.State;
            if (await HealthProblemAsync(state.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy)
            {
                return Refused(run, unhealthy);
            }

            return state.Stage switch
            {
                MoveStage.Planned or MoveStage.Copying or MoveStage.Verified or MoveStage.Promoted =>
                    Forward(journal, run with { Title = Title(state.Plan, "Déplacement") }, resuming: true, progress, cancellationToken),
                MoveStage.DeletingOriginals => Finish(journal, run, progress, cancellationToken),
                MoveStage.RollingBack => Back(journal, run, allowMissingDestination: false, progress, cancellationToken),
                _ => Refused(run, "Il n'y a rien à reprendre pour ce déplacement."),
            };
        });

    public Task<Simulation<FinalizePlan>> SimulateFinalizeAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                var blockers = new List<string>();
                var warnings = new List<string>();
                var lines = new List<RecapLine>();
                long? gain = null;
                if (Load(jobId, blockers) is { } state)
                {
                    if (state.Stage is not (MoveStage.AwaitingConfirmation or MoveStage.DeletingOriginals))
                    {
                        blockers.Add("Ce déplacement n'est pas en attente de confirmation.");
                    }

                    if (await HealthProblemAsync(state.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy)
                    {
                        blockers.Add(unhealthy);
                    }

                    CheckVolume(state.Plan.SourcePath, state.Plan.SourceVolumeSerial, blockers);
                    CheckVolume(state.Plan.DestinationPath, state.Plan.DestinationVolumeSerial, blockers);
                    if (blockers.Count == 0)
                    {
                        gain = Preview(state, state.DestinationPath, "La copie", blockers, warnings, cancellationToken);
                    }

                    lines.Add(new("Copie conservée", state.DestinationPath));
                    lines.Add(new("Originaux supprimés", OriginalsPath(state), RiskLevel.Medium));
                    lines.Add(new("Contrôle", "Chaque copie est relue juste avant de supprimer son original. En cas de différence, l'original est gardé."));
                    lines.Add(new("Une fois commencé", "Le retour en arrière n'est plus possible."));
                }

                return new Simulation<FinalizePlan>(
                    new(jobId),
                    new()
                    {
                        Title = "Confirmer le déplacement et supprimer les originaux",
                        Description = "Vérifiez d'abord que tout s'ouvre bien au nouvel emplacement. Les originaux sont supprimés définitivement, sans passer par la corbeille.",
                        Lines = lines,
                        EstimatedGainBytes = gain,
                        Risk = RiskLevel.Medium,
                        Reversibility = Reversibility.Irreversible,
                        Warnings = warnings,
                        Blockers = blockers,
                    },
                    _time);
            },
            cancellationToken);

    public Task<ExecutionReport> FinalizeAsync(
        ConfirmedPlan<FinalizePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return WithJobAsync(plan.Consume().JobId, "Confirmation du déplacement", async (journal, run) =>
            await HealthProblemAsync(journal.State.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy
                ? Refused(run, unhealthy)
                : Finish(journal, run, progress, cancellationToken));
    }

    public Task<Simulation<RollbackPlan>> SimulateRollbackAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                var blockers = new List<string>();
                var warnings = new List<string>();
                var lines = new List<RecapLine>();
                if (Load(jobId, blockers) is { } state)
                {
                    if (!CanRollBack(state.Stage))
                    {
                        blockers.Add("La suppression des originaux a commencé : le retour en arrière n'est plus possible. Reprenez plutôt la confirmation.");
                    }

                    if (await SourceHealthProblemAsync(state.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy)
                    {
                        // Revenir en arrière supprimerait la bonne copie au profit d'originaux sur un disque en panne.
                        blockers.Add(unhealthy);
                    }

                    CheckVolume(state.Plan.SourcePath, state.Plan.SourceVolumeSerial, blockers);
                    if (blockers.Count == 0)
                    {
                        var missing = new List<string>();
                        CheckVolume(state.Plan.DestinationPath, state.Plan.DestinationVolumeSerial, missing);
                        if (missing.Count > 0)
                        {
                            warnings.Add("Le disque de destination n'est pas branché : l'ancien emplacement sera remis en service, mais la copie restera sur ce disque. Rebranchez-le d'abord si vous voulez qu'elle soit retirée.");
                        }
                        else if (state.Stage == MoveStage.AwaitingConfirmation)
                        {
                            Preview(state, OriginalsPath(state), "L'original", blockers, warnings, cancellationToken);
                        }
                    }

                    lines.Add(new("Remis en service", state.Plan.SourcePath));
                    lines.Add(new("Copie retirée", state.Stage is MoveStage.AwaitingConfirmation or MoveStage.Promoted ? state.DestinationPath : state.PartialPath));
                    lines.Add(new("Fichiers modifiés ou ajoutés depuis", "Conservés avec la copie et listés à la fin."));
                }

                return new Simulation<RollbackPlan>(
                    new(jobId),
                    new()
                    {
                        Title = "Revenir à l'ancien emplacement",
                        Description = "L'ancien emplacement est remis en service, puis la copie est retirée, fichier par fichier, seulement si l'original identique est toujours là.",
                        Lines = lines,
                        Risk = RiskLevel.Low,
                        Reversibility = Reversibility.Reversible,
                        Warnings = warnings,
                        Blockers = blockers,
                    },
                    _time);
            },
            cancellationToken);

    public Task<ExecutionReport> RollbackAsync(
        ConfirmedPlan<RollbackPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return WithJobAsync(plan.Consume().JobId, "Retour à l'ancien emplacement", async (journal, run) =>
            await SourceHealthProblemAsync(journal.State.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy
                ? Refused(run, unhealthy)
                : Back(journal, run, allowMissingDestination: true, progress, cancellationToken));
    }

    private sealed record Run(string Title, DateTimeOffset StartedAt, IReadOnlyDictionary<string, long> FreeBefore);

    private Task<ExecutionReport> WithJobAsync(Guid job, string title, Func<MoveJournal, Run, Task<ExecutionReport>> action) =>
        Task.Run(async () =>
        {
            var run = new Run(title, _time.GetUtcNow(), new Dictionary<string, long>());
            try
            {
                using var journal = MoveJournal.Open(_journals, job, _time);
                run = run with { Title = Title(journal.State.Plan, title), FreeBefore = FreeSpace(journal.State.Plan) };
                return await action(journal, run).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return Refused(run, "Ce déplacement est introuvable.");
            }
            catch (OperationCanceledException)
            {
                return Refused(run, "annulé avant de commencer.", ActionOutcome.Cancelled);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Refused(run, e.Message);
            }
        });

    private ExecutionReport Forward(
        MoveJournal journal, Run run, bool resuming, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var state = journal.State;
        var engine = Engine(journal, progress);
        try
        {
            engine.RunForward(resuming, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return CleanUpAfterCancel(journal, engine, run);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Record(run, state, HistoryKind.Move, undo: false, new()
            {
                Title = run.Title,
                Outcome = ActionOutcome.Failed,
                Summary = $"Déplacement interrompu : {Explain(e)} {OriginalsSafe} Vous pouvez reprendre ou annuler.",
                Issues = state.Issues,
                ProcessedCount = state.Files.Count(f => f.Status == JobFileStatus.Copied),
                Verification = new(VerificationState.NotVerifiable, "Le déplacement n'est pas allé au bout."),
            });
        }

        var copied = state.Files.Count(f => f.Status == JobFileStatus.Copied);
        return Record(run, state, HistoryKind.Move, undo: true, new()
        {
            Title = run.Title,
            Outcome = state.Issues.Count > 0 ? ActionOutcome.Partial : ActionOutcome.Succeeded,
            Summary = $"{Format.Count(copied)} fichier(s) copiés vers {state.DestinationPath}. Les originaux sont gardés jusqu'à votre confirmation : aucun espace n'est encore libéré.",
            FreedBytes = 0,
            ProcessedCount = copied,
            Issues = state.Issues,
            Verification = new(VerificationState.Verified, "Chaque copie a été relue sur le disque : elle est identique à l'original."),
        });
    }

    private ExecutionReport CleanUpAfterCancel(MoveJournal journal, MoveEngine engine, Run run)
    {
        var state = journal.State;
        try
        {
            // L'annulation a été demandée : le nettoyage, lui, doit aller à son terme.
            engine.RollBack(allowMissingDestination: false, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Record(run, state, HistoryKind.Move, undo: false, new()
            {
                Title = run.Title,
                Outcome = ActionOutcome.Cancelled,
                Summary = $"Déplacement annulé. {OriginalsSafe} La copie incomplète n'a pas pu être retirée : {Explain(e)} Reprenez l'annulation depuis l'écran Déplacement.",
                Issues = Kept(state),
                Verification = new(VerificationState.NotVerifiable, "La copie incomplète est encore sur le disque de destination."),
            });
        }

        return Record(run, state, HistoryKind.Move, undo: false, new()
        {
            Title = run.Title,
            Outcome = ActionOutcome.Cancelled,
            Summary = $"Déplacement annulé et copie incomplète retirée. {OriginalsSafe}",
            Issues = Kept(state),
            Verification = VerifyRolledBack(state),
        });
    }

    private ExecutionReport Finish(
        MoveJournal journal, Run run, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var state = journal.State;
        var outcome = ActionOutcome.Succeeded;
        string? interruption = null;
        try
        {
            Engine(journal, progress).FinalizeMove(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            outcome = ActionOutcome.Cancelled;
            interruption = "Suppression arrêtée. Les fichiers restants existent aux deux emplacements : vous pourrez reprendre.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            outcome = ActionOutcome.Failed;
            interruption = $"Suppression interrompue : {Explain(e)} Aucun fichier n'est perdu, vous pourrez reprendre.";
        }

        var deleted = state.Files.Where(f => f.Status == JobFileStatus.OriginalDeleted).ToList();
        var kept = Kept(state);
        if (interruption is null && kept.Count > 0)
        {
            outcome = ActionOutcome.Partial;
        }

        return Record(run, state, HistoryKind.MoveFinalized, undo: false, new()
        {
            Title = run.Title,
            Outcome = outcome,
            Summary = interruption ?? (kept.Count == 0
                ? $"Déplacement terminé : {Format.Count(deleted.Count)} original(aux) supprimé(s), la copie est à {state.DestinationPath}."
                : $"Déplacement terminé : {Format.Count(deleted.Count)} original(aux) supprimé(s), {Format.Count(kept.Count)} élément(s) laissé(s) en place par sécurité."),
            FreedBytes = Freed(run, state.Plan.SourcePath),
            ProcessedCount = deleted.Count,
            Issues = kept,
            Verification = VerifyFinalized(state, deleted),
        });
    }

    private ExecutionReport Back(
        MoveJournal journal, Run run, bool allowMissingDestination, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var state = journal.State;
        var outcome = ActionOutcome.Succeeded;
        string? interruption = null;
        try
        {
            Engine(journal, progress).RollBack(allowMissingDestination, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            outcome = ActionOutcome.Cancelled;
            interruption = "Retour en arrière arrêté. Aucun fichier n'est perdu : vous pourrez le reprendre.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            outcome = ActionOutcome.Failed;
            interruption = $"Retour en arrière interrompu : {Explain(e)} Aucun fichier n'est perdu, vous pourrez le reprendre.";
        }

        var kept = Kept(state);
        if (interruption is null && kept.Count > 0)
        {
            outcome = ActionOutcome.Partial;
        }

        return Record(run, state, HistoryKind.MoveRolledBack, undo: false, new()
        {
            Title = run.Title,
            Outcome = outcome,
            Summary = interruption ?? (kept.Count == 0
                ? $"L'ancien emplacement est de nouveau en service : {state.OriginalRestorePath ?? state.Plan.SourcePath}."
                : $"L'ancien emplacement est de nouveau en service. {Format.Count(kept.Count)} élément(s) à regarder : rien de modifié n'a été supprimé."),
            ProcessedCount = state.Files.Count(f => f.Status == JobFileStatus.CopyDeleted),
            Issues = kept,
            Verification = VerifyRolledBack(state),
        });
    }

    private MoveEngine Engine(MoveJournal journal, IProgress<OperationProgress>? progress) =>
        new(_files, dependencies.Guard, dependencies.KnownFolders, journal, new MoveProgress(progress));

    private VerificationResult VerifyFinalized(MoveJobState state, List<JobFile> deleted)
    {
        if (state.Stage != MoveStage.Completed)
        {
            return new(VerificationState.NotVerifiable, "La suppression n'est pas allée au bout.");
        }

        try
        {
            var missing = deleted.Count(f => _files.Find(PathOf(state, state.DestinationPath, f)) is null);
            return missing == 0
                ? new(VerificationState.Verified, "Tous les fichiers dont l'original a été supprimé sont présents au nouvel emplacement.")
                : new(VerificationState.Mismatch, $"{Format.Count(missing)} fichier(s) absents du nouvel emplacement, sans doute supprimés par vous depuis la copie.");
        }
        catch (MoveIOException e)
        {
            return new(VerificationState.NotVerifiable, e.Message);
        }
    }

    private VerificationResult VerifyRolledBack(MoveJobState state)
    {
        if (state.Stage != MoveStage.RolledBack)
        {
            return new(VerificationState.NotVerifiable, "Le retour en arrière n'est pas allé au bout.");
        }

        try
        {
            return _files.Find(state.OriginalRestorePath ?? state.Plan.SourcePath) is { IsLink: false }
                ? new(VerificationState.Verified, "Vos fichiers d'origine sont à leur place.")
                : new(VerificationState.Mismatch, "L'ancien emplacement est absent. Les copies ont été conservées.");
        }
        catch (MoveIOException e)
        {
            return new(VerificationState.NotVerifiable, e.Message);
        }
    }

    private static string Explain(Exception e) => e.Message.TrimEnd().TrimEnd('.') + ".";

    private static List<ActionIssue> Kept(MoveJobState state) =>
        [.. state.Files.Where(f => f.KeptReason is not null).Select(f => new ActionIssue(f.RelativePath, f.KeptReason!)), .. state.Issues];

    private ExecutionReport Refused(Run run, string reason, ActionOutcome outcome = ActionOutcome.Failed) => new()
    {
        Title = run.Title,
        Outcome = outcome,
        Summary = $"Rien n'a été modifié : {reason}",
        Verification = new(VerificationState.Verified, "Aucun fichier n'a été touché."),
        StartedAt = run.StartedAt,
        FinishedAt = _time.GetUtcNow(),
    };

    /// <summary>L'historique est écrit après coup : son échec est signalé mais ne change rien au déplacement.</summary>
    private ExecutionReport Record(Run run, MoveJobState state, HistoryKind kind, bool undo, ExecutionReport report)
    {
        report = report with { StartedAt = run.StartedAt, FinishedAt = _time.GetUtcNow() };
        try
        {
            dependencies.History.Append(new()
            {
                Id = report.Id,
                Date = report.FinishedAt,
                Kind = kind,
                Title = report.Title,
                Summary = report.Summary,
                Outcome = report.Outcome,
                FreedBytes = report.FreedBytes,
                Issues = report.Issues,
                Undo = undo ? new(UndoKind.MoveRollback, state.Plan.JobId.ToString("D", CultureInfo.InvariantCulture)) : null,
                FreeBefore = run.FreeBefore,
                FreeAfter = FreeSpace(state.Plan),
            });
            if (state.Stage == MoveStage.RolledBack)
            {
                MarkUndone(state.Plan.JobId, report.FinishedAt);
            }

            return report;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return report with { Issues = [.. report.Issues, new("Historique", "Cette opération n'a pas pu y être inscrite : " + e.Message)] };
        }
    }

    private void MarkUndone(Guid job, DateTimeOffset date)
    {
        foreach (var entry in dependencies.History.Load())
        {
            if (entry is { UndoneAt: null, Undo: { Kind: UndoKind.MoveRollback } undo }
                && Guid.TryParse(undo.Payload, out var id) && id == job)
            {
                dependencies.History.MarkUndone(entry.Id, date);
            }
        }
    }

    private List<MoveJob> LoadOpenJobs()
    {
        var jobs = new List<MoveJob>();
        foreach (var id in _journals.List())
        {
            try
            {
                var content = MoveJournalCodec.Decode(_journals.Read(id), id);
                if (content.Records.Count == 0)
                {
                    // Coupure pendant la toute première écriture : rien n'avait commencé.
                    continue;
                }

                var state = MoveJobState.Replay(content.Records);
                if (!state.IsClosed)
                {
                    jobs.Add(ToJob(state, _journals.IsInUse(id)));
                }
            }
            catch (FileNotFoundException)
            {
                // Retiré entre la liste et la lecture.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                jobs.Add(Damaged(id, e));
            }
        }

        return jobs;
    }

    private static MoveJob ToJob(MoveJobState state, bool running)
    {
        var active = state.Stage != MoveStage.AwaitingConfirmation;
        return new()
        {
            Id = state.Plan.JobId,
            Plan = state.Plan,
            Stage = state.Stage,
            CreatedAt = state.CreatedAt,
            UpdatedAt = state.UpdatedAt,
            CopiedBytes = state.Files.Where(f => f.Status is JobFileStatus.Copied or JobFileStatus.OriginalDeleted).Sum(f => f.Size),
            WasInterrupted = active && !running,
            CanResume = active && !running,
            CanRollBack = CanRollBack(state.Stage) && !running,
            CurrentDestinationPath = state.DestinationPath,
            KeptFiles = Kept(state),
        };
    }

    private static MoveJob Damaged(Guid id, Exception error)
    {
        var plan = (error as MoveJournalCorruptedException)?.Plan ?? new MovePlan
        {
            JobId = id,
            Request = new() { Kind = MoveKind.UserItem, SourcePath = Format.Unknown, DestinationDirectory = Format.Unknown },
            SourcePath = Format.Unknown,
            DestinationPath = Format.Unknown,
            IsDirectory = true,
            Files = [],
            Directories = [],
        };
        return new()
        {
            Id = id,
            Plan = plan,
            Stage = MoveStage.Planned,
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch,
            WasInterrupted = true,
            Problem = $"{Explain(error)} Vos fichiers sont à l'ancien emplacement, au nouveau, ou aux deux : ne supprimez rien avant d'avoir comparé les deux dossiers.",
        };
    }

    private static bool CanRollBack(MoveStage stage) =>
        stage is not (MoveStage.DeletingOriginals or MoveStage.Completed or MoveStage.RolledBack);

    private MoveJobState? Load(Guid job, List<string> blockers)
    {
        try
        {
            if (_journals.IsInUse(job))
            {
                blockers.Add(new MoveJobBusyException().Message);
                return null;
            }

            var content = MoveJournalCodec.Decode(_journals.Read(job), job);
            if (content.Records.Count > 0)
            {
                var state = MoveJobState.Replay(content.Records);
                if (!state.IsClosed)
                {
                    return state;
                }
            }

            blockers.Add("Ce déplacement est déjà terminé.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            blockers.Add(e is FileNotFoundException ? "Ce déplacement est introuvable." : e.Message);
        }

        return null;
    }

    private void CheckVolume(string path, string? serial, List<string> problems)
    {
        if (_files.GetVolume(MoveNames.Parent(path)) is not { } volume || !string.Equals(volume.Serial, serial, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"Le disque {path[..2]} n'est pas branché, ou un autre disque a pris sa place.");
        }
    }

    /// <summary>
    /// Aperçu rapide, sans relire les contenus : compte les fichiers dont l'autre exemplaire manque ou a changé de taille.
    /// </summary>
    /// <returns>Taille des fichiers a priori supprimables.</returns>
    private long? Preview(
        MoveJobState state, string otherRoot, string other, List<string> blockers, List<string> warnings, CancellationToken cancellationToken)
    {
        long size = 0;
        var different = 0;
        try
        {
            if (_files.Find(otherRoot) is null)
            {
                blockers.Add($"{other} est introuvable à {otherRoot} : rien ne sera supprimé.");
                return null;
            }

            foreach (var file in state.Files.Where(f => f.Status == JobFileStatus.Copied))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_files.Find(PathOf(state, otherRoot, file)) is { IsPlainFile: true } entry && entry.Size == file.Size)
                {
                    size += file.Size;
                }
                else
                {
                    different++;
                }
            }
        }
        catch (MoveIOException e)
        {
            blockers.Add("Contrôle impossible : " + e.Message);
            return null;
        }

        if (different > 0)
        {
            warnings.Add($"{Format.Count(different)} fichier(s) ont été modifiés ou supprimés depuis la copie : ils seront conservés et listés.");
        }

        return size;
    }

    private static string OriginalsPath(MoveJobState state) =>
        state.Plan.Request.LeaveLink && state.OriginalRenameStarted ? state.OriginalAsidePath : state.Plan.SourcePath;

    private static string PathOf(MoveJobState state, string root, JobFile file) =>
        state.Plan.IsDirectory ? MoveNames.Join(root, file.RelativePath) : root;

    private async Task<string?> HealthProblemAsync(MovePlan plan, CancellationToken cancellationToken) =>
        await SourceHealthProblemAsync(plan, cancellationToken).ConfigureAwait(false)
        ?? (await HealthOfAsync(plan.DestinationPath, cancellationToken).ConfigureAwait(false) == HealthState.Unhealthy
            ? MoveTargetAssessor.UnhealthyTarget
            : null);

    private async Task<string?> SourceHealthProblemAsync(MovePlan plan, CancellationToken cancellationToken) =>
        await HealthOfAsync(plan.SourcePath, cancellationToken).ConfigureAwait(false) == HealthState.Unhealthy
            ? MoveTargetAssessor.UnhealthySource
            : null;

    /// <summary>Un disque débranché ou sans information est « inconnu » : la présence du volume est contrôlée ailleurs.</summary>
    private async Task<HealthState> HealthOfAsync(string path, CancellationToken cancellationToken)
    {
        var snapshot = await dependencies.Storage.ReadAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.FindVolume(path) is { } volume ? snapshot.HealthOf(volume) : HealthState.Unknown;
    }

    private Dictionary<string, long> FreeSpace(MovePlan plan)
    {
        var free = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in new[] { plan.SourcePath, plan.DestinationPath })
        {
            if (_files.GetVolume(MoveNames.Parent(path)) is { FreeBytes: { } bytes } volume)
            {
                free[volume.Root] = bytes;
            }
        }

        return free;
    }

    /// <summary>Mesuré sur le disque, pas additionné ; <c>null</c> si l'espace n'a pas augmenté (autre programme actif).</summary>
    private long? Freed(Run run, string path) =>
        _files.GetVolume(MoveNames.Parent(path)) is { FreeBytes: { } after } volume && run.FreeBefore.TryGetValue(volume.Root, out var before) && after >= before
            ? after - before
            : null;

    private MoveKind? KindOf(string path)
    {
        var folders = dependencies.KnownFolders.List();
        return folders.Any(f => string.Equals(f.CurrentPath, path, WindowsPath.Comparison)) ? MoveKind.KnownFolder : MoveKind.UserItem;
    }

    private static string Title(MovePlan plan, string action) => $"{action} : {MoveNames.Leaf(plan.SourcePath)}";
}
