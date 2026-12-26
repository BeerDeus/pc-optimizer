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
/// l'utilisateur pendant la copie nettoie tout de suite ; dans aucun des deux cas un original n'est supprimé.
/// </summary>
public sealed class MoveService(MoveDependencies dependencies) : IMoveService
{
    // Ce que l'application a fait, seule chose qu'elle sache : elle n'a pas relu les originaux.
    private const string OriginalsSafe = "PC Optimizer n'a supprimé aucun de vos fichiers d'origine.";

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
                catch (Exception e) when (IsExpected(e))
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
                catch (Exception e) when (IsExpected(e))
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
        Task.Run<IReadOnlyList<MoveJob>>(
            async () =>
            {
                var jobs = LoadOpenJobs();
                for (var i = 0; i < jobs.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var situation = await ReadSituationAsync(jobs[i].Id, cancellationToken).ConfigureAwait(false);
                    jobs[i] = jobs[i] with { CanClose = situation.CloseReason is not null };
                }

                return jobs;
            },
            cancellationToken);

    public Task<ExecutionReport> ResumeAsync(
        Guid jobId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        WithJobAsync(jobId, "Reprise du déplacement", async (journal, run) =>
        {
            var state = journal.State;
            if (state.Stage != MoveStage.Closing && await HealthProblemAsync(state.Plan, cancellationToken).ConfigureAwait(false) is { } unhealthy)
            {
                return Refused(run, unhealthy);
            }

            return state.Stage switch
            {
                MoveStage.Planned or MoveStage.Copying or MoveStage.Verified or MoveStage.Promoted =>
                    Forward(journal, run with { Title = Title(state.Plan, "Déplacement") }, resuming: true, progress, cancellationToken),
                MoveStage.AwaitingConfirmation when IsSwitchUndone(state) =>
                    Forward(journal, run with { Title = Title(state.Plan, "Déplacement") }, resuming: true, progress, cancellationToken),
                MoveStage.DeletingOriginals => Finish(journal, run, progress, cancellationToken),
                MoveStage.Closing => Closed(journal, run),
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
                    if (blockers.Count == 0 && IsSwitchUndone(state))
                    {
                        blockers.Add("La mise en service de la copie a été perdue, sans doute dans une coupure de courant. Reprenez d'abord ce déplacement : aucun fichier n'est concerné.");
                    }

                    if (blockers.Count == 0)
                    {
                        gain = Preview(state, state.DestinationPath, "La copie", blockers, warnings, cancellationToken);
                    }

                    lines.Add(new("Copie conservée", state.DestinationPath));
                    lines.Add(new("Originaux supprimés", OriginalsPath(state), RiskLevel.Medium));
                    lines.Add(new("Contrôle", "Chaque copie est relue juste avant de supprimer son original. En cas de différence, l'original est gardé."));
                    lines.Add(new("Sauvegarde en ligne", "Si l'ancien emplacement est synchronisé (Google Drive, Dropbox…), la suppression peut aussi s'appliquer en ligne et sur vos autres appareils.", RiskLevel.Medium));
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
                var risk = RiskLevel.Low;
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
                    lines.Add(new("Remis en service", state.Plan.SourcePath));
                    if (blockers.Count == 0)
                    {
                        risk = PreviewRollback(state, blockers, warnings, lines, cancellationToken);
                    }

                    lines.Add(new("Contrôle", "Chaque original est relu juste avant de retirer sa copie. En cas de différence, la copie est gardée et listée."));
                }

                return new Simulation<RollbackPlan>(
                    new(jobId),
                    new()
                    {
                        Title = "Revenir à l'ancien emplacement",
                        Description = "L'ancien emplacement est remis en service, puis la copie est retirée, fichier par fichier, seulement si l'original identique est toujours là.",
                        Lines = lines,
                        Risk = risk,

                        // Les copies retirées ne reviennent pas : il faudrait refaire tout le déplacement.
                        Reversibility = Reversibility.Irreversible,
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

    public Task<Simulation<ClosePlan>> SimulateCloseAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.Run(
            async () =>
            {
                var situation = await ReadSituationAsync(jobId, cancellationToken).ConfigureAwait(false);
                var lines = new List<RecapLine>();
                var warnings = new List<string>();
                if (situation.CloseReason is { } reason)
                {
                    lines.Add(new("Pourquoi", reason));
                }

                if (situation.State is { } state)
                {
                    var deleted = state.Files.Count(f => f.Status == JobFileStatus.OriginalDeleted);
                    var left = state.Files.Count - deleted;
                    lines.Add(new("Ancien emplacement", $"{OriginalsPath(state)} : {Format.Count(left)} fichier(s) que PC Optimizer n'y a pas supprimé(s)"));
                    lines.Add(new("Destination", state.DestinationPath));
                    if (deleted > 0)
                    {
                        warnings.Add($"{Format.Count(deleted)} fichier(s) ne sont plus que sur le disque de destination. Gardez ce disque : s'il est seulement débranché, rebranchez-le et reprenez au lieu de retirer ce déplacement.");
                    }

                    warnings.Add("PC Optimizer ne pourra plus terminer ni annuler ce déplacement à votre place.");
                }
                else if (situation.CloseReason is not null)
                {
                    lines.Add(new("Ancien emplacement", situation.DamagedPlan?.SourcePath ?? Format.Unknown));
                    lines.Add(new("Destination prévue", situation.DamagedPlan?.DestinationPath ?? Format.Unknown));
                    lines.Add(new("Journal", "Conservé dans le sous-dossier « archives », pas supprimé"));
                    warnings.Add("Vos fichiers peuvent être à l'ancien emplacement, au nouveau, ou aux deux. Comparez les deux dossiers avant de supprimer quoi que ce soit.");
                }

                return new Simulation<ClosePlan>(
                    new(jobId),
                    new()
                    {
                        Title = "Retirer ce déplacement de la liste",
                        Description = situation.State?.Stage is MoveStage.DeletingOriginals or MoveStage.AwaitingConfirmation or MoveStage.Closing
                            ? "Aucun fichier n'est supprimé. Si le disque de destination est perdu, les originaux restants sont remis en service à l'ancien emplacement."
                            : "Aucun fichier n'est supprimé ni déplacé.",
                        Lines = lines,
                        Risk = RiskLevel.Low,
                        Reversibility = Reversibility.Irreversible,
                        Warnings = warnings,
                        Blockers = situation.CloseReason is null ? [situation.Refusal ?? "Ce déplacement est introuvable."] : [],
                    },
                    _time);
            },
            cancellationToken);

    public Task<ExecutionReport> CloseAsync(ConfirmedPlan<ClosePlan> plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var job = plan.Consume().JobId;
        return Task.Run(
            async () =>
            {
                // Le disque a pu revenir depuis le récapitulatif : la vraie issue redevient alors possible.
                var situation = await ReadSituationAsync(job, CancellationToken.None).ConfigureAwait(false);
                var run = new Run("Déplacement retiré de la liste", _time.GetUtcNow(), new Dictionary<string, long>());
                if (cancellationToken.IsCancellationRequested)
                {
                    return Refused(run, "annulé avant de commencer.", ActionOutcome.Cancelled);
                }

                return situation switch
                {
                    { CloseReason: null } => Refused(run, situation.Refusal ?? "Ce déplacement est introuvable."),
                    { State: null } => ArchiveDamaged(job, run),
                    _ => await WithJobAsync(job, run.Title, (journal, open) => Task.FromResult(Closed(journal, open))).ConfigureAwait(false),
                };
            },
            CancellationToken.None);
    }

    private ExecutionReport Closed(MoveJournal journal, Run run)
    {
        var state = journal.State;
        try
        {
            Engine(journal, null).Close();
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Refused(run, Explain(e)) with { Summary = $"Ce déplacement n'a pas pu être retiré de la liste : {Explain(e)} Aucun fichier n'a été supprimé." };
        }

        return Record(run, state, HistoryKind.Move, undo: false, new()
        {
            Title = run.Title,
            Outcome = state.Issues.Count > 0 ? ActionOutcome.Partial : ActionOutcome.Succeeded,
            Summary = "Ce déplacement est retiré de la liste. Aucun fichier n'a été supprimé.",
            Issues = Kept(state),
            Verification = new(VerificationState.NotVerifiable, "Un disque manque ou est en panne : les fichiers n'ont pas été relus."),
        });
    }

    private ExecutionReport ArchiveDamaged(Guid job, Run run)
    {
        try
        {
            if (_journals.Archive(job, bytes => IsDamaged(job, bytes)) is not { } archive)
            {
                return Refused(run, "le journal est de nouveau lisible. Actualisez la liste.");
            }

            return new()
            {
                Title = run.Title,
                Outcome = ActionOutcome.Succeeded,
                Summary = "Ce déplacement est retiré de la liste. Aucun de vos fichiers n'a été touché.",
                Issues = [new("Journal abîmé", "Conservé ici : " + archive)],
                Verification = new(VerificationState.Verified, "Seul le journal de PC Optimizer a été rangé ailleurs."),
                StartedAt = run.StartedAt,
                FinishedAt = _time.GetUtcNow(),
            };
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Refused(run, e.Message);
        }
    }

    /// <param name="State">État lu, <c>null</c> si le journal est abîmé ou absent.</param>
    /// <param name="DamagedPlan">Plan encore lisible d'un journal abîmé.</param>
    /// <param name="CloseReason">Pourquoi ce déplacement est sans issue ; <c>null</c> si une vraie issue existe.</param>
    /// <param name="Refusal">Quand la clôture est refusée : quoi faire à la place.</param>
    private sealed record Situation(MoveJobState? State, MovePlan? DamagedPlan, string? CloseReason, string? Refusal);

    /// <summary>La clôture abandonne des vérifications : elle n'est offerte que si aucune autre action ne peut aboutir.</summary>
    private async Task<Situation> ReadSituationAsync(Guid job, CancellationToken cancellationToken)
    {
        MoveJobState state;
        try
        {
            if (_journals.IsInUse(job))
            {
                return new(null, null, null, new MoveJobBusyException().Message);
            }

            var content = MoveJournalCodec.Decode(_journals.Read(job), job);
            if (content.Records.Count == 0)
            {
                return new(null, null, null, "Ce déplacement n'a jamais commencé.");
            }

            state = MoveJobState.Replay(content.Records);
        }
        catch (Exception e) when (e is MoveJournalCorruptedException or InvalidOperationException)
        {
            return new(null, (e as MoveJournalCorruptedException)?.Plan, "Le journal de ce déplacement est abîmé.", null);
        }
        catch (Exception e) when (IsExpected(e))
        {
            // Illisible pour l'instant n'est pas abîmé : rien ne prouve que ce déplacement est sans issue.
            return new(null, null, null, e is FileNotFoundException ? "Ce déplacement est introuvable." : e.Message);
        }

        if (state.IsClosed)
        {
            return new(state, null, null, "Ce déplacement est déjà terminé.");
        }

        if (state.Stage == MoveStage.Closing)
        {
            return new(state, null, "Ce retrait a été interrompu.", null);
        }

        var plan = state.Plan;
        var sourceProblem = VolumeProblem(plan.SourcePath, plan.SourceVolumeSerial)
            ?? await SourceHealthProblemAsync(plan, cancellationToken).ConfigureAwait(false);
        try
        {
            if (CanRollBack(state.Stage) && sourceProblem is null
                && (state.Stage != MoveStage.AwaitingConfirmation || _files.Find(OriginalsPath(state)) is not null))
            {
                return new(state, null, null, "Vous pouvez encore revenir à l'ancien emplacement : c'est plus sûr que de retirer ce déplacement.");
            }

            var problem = sourceProblem
                ?? VolumeProblem(plan.DestinationPath, plan.DestinationVolumeSerial)
                ?? (await HealthOfAsync(plan.DestinationPath, cancellationToken).ConfigureAwait(false) == HealthState.Unhealthy
                    ? MoveTargetAssessor.UnhealthyTarget
                    : null)
                ?? (state.Stage is MoveStage.AwaitingConfirmation or MoveStage.DeletingOriginals && _files.Find(state.DestinationPath) is null
                    ? $"La copie est introuvable : {state.DestinationPath}"
                    : null);
            return problem is null
                ? new(state, null, null, "Ce déplacement peut encore être terminé : reprenez-le ou confirmez-le.")
                : new(state, null, problem, null);
        }
        catch (MoveIOException e)
        {
            return new(state, null, null, "Contrôle impossible : " + e.Message);
        }
    }

    private static bool IsDamaged(Guid job, byte[] bytes)
    {
        try
        {
            MoveJobState.Replay(MoveJournalCodec.Decode(bytes, job).Records);
            return false;
        }
        catch (Exception e) when (e is MoveJournalCorruptedException or InvalidOperationException)
        {
            return true;
        }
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
            catch (Exception e) when (IsExpected(e))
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
        catch (OperationCanceledException) when (state.Stage != MoveStage.AwaitingConfirmation)
        {
            return CleanUpAfterCancel(journal, engine, run);
        }
        catch (OperationCanceledException)
        {
            return Refused(run, "reprise arrêtée, la mise en service de la copie reste à refaire.", ActionOutcome.Cancelled);
        }
        catch (Exception e) when (IsExpected(e))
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
            Verification = VerifyForward(engine),
        });
    }

    private static VerificationResult VerifyForward(MoveEngine engine) => engine switch
    {
        { ChangedCopies: > 0 } => new(
            VerificationState.Mismatch,
            $"{Format.Count(engine.ChangedCopies)} copie(s) ont changé depuis leur mise en service ; les autres ont été relues et sont identiques à l'original."),
        { CopiesReadFromDisk: true } => new(VerificationState.Verified, "Chaque copie a été relue sur le disque : elle est identique à l'original."),
        _ => new(
            VerificationState.Verified,
            "Chaque copie a été relue et est identique à l'original. Ce disque ne permet pas la relecture directe : elle est passée par la mémoire de Windows."),
    };

    private ExecutionReport CleanUpAfterCancel(MoveJournal journal, MoveEngine engine, Run run)
    {
        var state = journal.State;
        try
        {
            // L'annulation a été demandée : le nettoyage, lui, doit aller à son terme.
            engine.RollBack(allowMissingDestination: false, CancellationToken.None);
        }
        catch (Exception e) when (IsExpected(e))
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
            interruption = "Suppression arrêtée. Les originaux restants n'ont pas été touchés : vous pourrez reprendre.";
        }
        catch (Exception e) when (IsExpected(e))
        {
            outcome = ActionOutcome.Failed;
            interruption = $"Suppression interrompue : {Explain(e)} Chaque original supprimé avait une copie identique, relue juste avant. Vous pourrez reprendre.";
        }

        var gone = state.Files.Where(f => f.Status == JobFileStatus.OriginalDeleted).ToList();
        var deleted = gone.Count(f => !f.WasAbsent);
        var absent = gone.Count - deleted;
        var result = $"{Format.Count(deleted)} original(aux) supprimé(s)"
            + (absent > 0 ? $", {Format.Count(absent)} déjà absent(s)" : string.Empty);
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
                ? $"Déplacement terminé : {result}. La copie est à {state.DestinationPath}."
                : $"Déplacement terminé : {result}. {Format.Count(kept.Count)} élément(s) à regarder."),
            FreedBytes = Freed(run, state.Plan.SourcePath),
            ProcessedCount = deleted,
            Issues = kept,
            Verification = VerifyFinalized(state, gone),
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
            interruption = "Retour en arrière arrêté. Les copies restantes n'ont pas été touchées : vous pourrez le reprendre.";
        }
        catch (Exception e) when (IsExpected(e))
        {
            outcome = ActionOutcome.Failed;
            interruption = $"Retour en arrière interrompu : {Explain(e)} Aucune copie n'a été retirée sans son original identique, relu juste avant. Vous pourrez reprendre.";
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
            var survey = OriginalsSurvey.Read(_files, state, state.OriginalRestorePath ?? state.Plan.SourcePath);
            var different = state.Files.Count(f => f.KeptReason is not null);
            return survey switch
            {
                { Missing: > 0 } => new(
                    VerificationState.Mismatch,
                    $"{Format.Count(survey.Missing)} fichier(s) d'origine sur {Format.Count(survey.Total)} sont absents de l'ancien emplacement. Leur copie n'a pas été retirée."),
                _ when different > 0 => new(
                    VerificationState.Mismatch,
                    $"Tous les fichiers d'origine sont présents, mais {Format.Count(different)} copie(s) gardée(s) n'ont pas pu être confirmées identiques. Comparez-les avant de les supprimer."),
                { Changed: > 0 } => new(
                    VerificationState.Verified,
                    $"Tous les fichiers d'origine sont présents. {Format.Count(survey.Changed)} ont changé de taille ou de date depuis le début du déplacement."),
                _ => new(VerificationState.Verified, "Tous les fichiers d'origine sont à leur place, avec leur taille et leur date d'avant."),
            };
        }
        catch (MoveIOException e)
        {
            return new(VerificationState.NotVerifiable, e.Message);
        }
    }

    /// <summary>
    /// Échecs à raconter à l'utilisateur au lieu de les laisser remonter. InvalidOperationException : journal incohérent,
    /// ou pilote qui répond n'importe quoi ; dans les deux cas le moteur s'est arrêté avant l'effet suivant.
    /// </summary>
    private static bool IsExpected(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException;

    private static string Explain(Exception e) => e.Message.TrimEnd().TrimEnd('.') + ".";

    /// <summary>Un fichier gardé est désigné par son emplacement complet : c'est là que l'utilisateur doit aller voir.</summary>
    private static List<ActionIssue> Kept(MoveJobState state)
    {
        var root = state.Stage is MoveStage.RollingBack or MoveStage.RolledBack
            ? state.RollbackOfPromoted ? state.DestinationPath : state.PayloadPath
            : OriginalsPath(state);
        return [.. state.Files.Where(f => f.KeptReason is not null).Select(f => new ActionIssue(PathOf(state, root, f), f.KeptReason!)), .. state.Issues];
    }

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
        catch (Exception e) when (IsExpected(e))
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
            catch (Exception e) when (IsExpected(e))
            {
                jobs.Add(Damaged(id, e));
            }
        }

        return jobs;
    }

    private bool IsSwitchUndone(MoveJobState state)
    {
        try
        {
            return state.Stage == MoveStage.AwaitingConfirmation && MoveEngine.IsSwitchUndone(_files, dependencies.KnownFolders, state);
        }
        catch (Exception e) when (IsExpected(e))
        {
            // Illisible n'est pas défait : les contrôles de chaque action diront pourquoi.
            return false;
        }
    }

    private MoveJob ToJob(MoveJobState state, bool running)
    {
        var active = state.Stage != MoveStage.AwaitingConfirmation || IsSwitchUndone(state);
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
        stage is not (MoveStage.DeletingOriginals or MoveStage.Completed or MoveStage.RolledBack or MoveStage.Closing or MoveStage.Closed);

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
        catch (Exception e) when (IsExpected(e))
        {
            blockers.Add(e is FileNotFoundException ? "Ce déplacement est introuvable." : e.Message);
        }

        return null;
    }

    private void CheckVolume(string path, string? serial, List<string> problems)
    {
        if (VolumeProblem(path, serial) is { } problem)
        {
            problems.Add(problem);
        }
    }

    private string? VolumeProblem(string path, string? serial) =>
        _files.GetVolume(MoveNames.Parent(path)) is { } volume && string.Equals(volume.Serial, serial, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"Le disque {path[..2]} n'est pas branché, ou un autre disque a pris sa place.";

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

    /// <summary>Après une interruption, seul le disque dit si l'original est encore mis de côté.</summary>
    private string LocateOriginals(MoveJobState state) =>
        state.OriginalRenameStarted && _files.Find(state.OriginalAsidePath) is not null
            ? state.OriginalAsidePath
            : state.OriginalRestorePath ?? state.Plan.SourcePath;

    /// <summary>Dit ce que le retour change vraiment : ce qui manque à l'ancien emplacement, et le travail fait depuis.</summary>
    private RiskLevel PreviewRollback(
        MoveJobState state, List<string> blockers, List<string> warnings, List<RecapLine> lines, CancellationToken cancellationToken)
    {
        try
        {
            var isPresent = VolumeProblem(state.Plan.DestinationPath, state.Plan.DestinationVolumeSerial) is null;
            var isInService = state.SwitchedAt is not null || state.KnownFolderNew is not null || state.OriginalRenameStarted;
            var root = LocateOriginals(state);
            var survey = OriginalsSurvey.Read(_files, state, root);
            if (isInService && _files.Find(root) is null)
            {
                blockers.Add($"L'ancien emplacement est introuvable ({root}) : il n'y a rien à remettre en service.");
                return RiskLevel.High;
            }

            var movesPlace = state.KnownFolderNew is not null || state.OriginalRenameStarted;
            if (survey.Missing > 0)
            {
                if (isPresent && movesPlace && survey.IsMuchMissing)
                {
                    blockers.Add(survey.Refusal);
                    return RiskLevel.High;
                }

                warnings.Add($"{Format.Count(survey.Missing)} fichier(s) d'origine sur {Format.Count(survey.Total)} manquent à l'ancien emplacement. Leur copie sera gardée et listée.");
            }

            var place = isInService ? state.DestinationPath : state.PartialPath;
            var since = Format.DateTime(state.SwitchedAt ?? state.UpdatedAt);
            if (!isPresent)
            {
                lines.Add(new("Copie laissée", place));
                warnings.Add("Le disque de destination n'est pas branché : l'ancien emplacement sera remis en service, mais la copie restera sur ce disque. Rebranchez-le d'abord si vous voulez qu'elle soit contrôlée et retirée."
                    + (isInService ? $" Vos fichiers créés ou modifiés depuis le {since} sont uniquement sur ce disque : ne l'effacez pas." : string.Empty));
                return isInService ? RiskLevel.High : RiskLevel.Low;
            }

            lines.Add(new("Copie retirée", place));
            if (!isInService || _files.Find(state.DestinationPath) is null)
            {
                return survey.Missing > 0 ? RiskLevel.Medium : RiskLevel.Low;
            }

            var recent = RecentWork.Read(_files, state, cancellationToken);
            if (recent.IsEmpty)
            {
                lines.Add(new("Travail récent", $"Aucun fichier modifié ni ajouté depuis le {since}, d'après les tailles et les dates"));
                return survey.Missing > 0 ? RiskLevel.Medium : RiskLevel.Low;
            }

            var summary = $"{Format.Count(recent.Modified.Count)} modifié(s), {Format.Count(recent.Added.Count)} nouveau(x) depuis le {since}";
            lines.Add(new("Travail récent", summary, RiskLevel.Medium));
            warnings.Add($"{summary} : ces fichiers resteront dans {state.DestinationPath}"
                + (movesPlace ? $" et ne seront plus dans « {MoveNames.Leaf(state.Plan.SourcePath)} », où vous retrouverez les anciennes versions." : ".")
                + $" {MovePlanner.Examples([.. recent.Modified, .. recent.Added])}");
            return RiskLevel.Medium;
        }
        catch (MoveIOException e)
        {
            blockers.Add("Contrôle impossible : " + e.Message);
            return RiskLevel.High;
        }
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
