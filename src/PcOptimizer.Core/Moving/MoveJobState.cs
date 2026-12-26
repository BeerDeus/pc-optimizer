using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Moving;

internal enum JobFileStatus
{
    /// <summary>À copier, ou copie à refaire.</summary>
    Pending,

    /// <summary>Copie relue sur le disque et identique.</summary>
    Copied,

    /// <summary>L'original a disparu avant d'avoir pu être copié.</summary>
    Vanished,
    OriginalDeleted,
    CopyDeleted,
}

internal sealed class JobFile(int index, string relativePath, long size, DateTime lastWriteUtc)
{
    public int Index { get; } = index;

    public string RelativePath { get; } = relativePath;

    public long Size { get; set; } = size;

    public DateTime LastWriteUtc { get; set; } = lastWriteUtc;

    public FileFingerprint? Fingerprint { get; set; }

    public JobFileStatus Status { get; set; }

    /// <summary>Déjà absent au moment de le supprimer.</summary>
    public bool WasAbsent { get; set; }

    /// <summary>Raison pour laquelle l'original (confirmation) ou la copie (retour) a été conservé.</summary>
    public string? KeptReason { get; set; }
}

/// <summary>
/// État d'un déplacement : uniquement le résultat de la relecture du journal. En marche normale comme au redémarrage,
/// il ne change que par <see cref="Apply"/> : les deux ne peuvent donc pas diverger.
/// </summary>
internal sealed class MoveJobState
{
    private readonly List<JobFile> _files = [];
    private readonly List<string> _directories = [];
    private readonly List<string> _links = [];
    private readonly List<ActionIssue> _issues = [];
    private readonly HashSet<string> _setAside = new(StringComparer.OrdinalIgnoreCase);
    private MovePlan? _plan;

    public MovePlan Plan => _plan ?? throw new InvalidOperationException("Journal sans plan.");

    public MoveStage Stage { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Mise en service de la copie : tout travail plus récent n'existe que là.</summary>
    public DateTimeOffset? SwitchedAt { get; private set; }

    /// <summary>Copies précédentes gardées sous un autre nom, relatives au contenu copié : jamais supprimées.</summary>
    public IReadOnlySet<string> SetAside => _setAside;

    public IReadOnlyList<JobFile> Files => _files;

    /// <summary>Sous-dossiers, parents avant enfants.</summary>
    public IReadOnlyList<string> Directories => _directories;

    public IReadOnlyList<string> Links => _links;

    public IReadOnlyList<ActionIssue> Issues => _issues;

    /// <summary>Nom final, éventuellement « nom (2) ».</summary>
    public string DestinationPath { get; private set; } = string.Empty;

    public string PartialPath { get; private set; } = string.Empty;

    public string PayloadPath => MoveNames.Join(PartialPath, MoveNames.PayloadName);

    public string MarkerPath => MoveNames.Join(PartialPath, MoveNames.MarkerName(Plan.JobId));

    /// <summary>Écrit juste après le renommage final, pour que celui-ci soit physiquement sur le disque.</summary>
    public string SealPath => MarkerPath + ".fin";

    /// <summary>Nom donné à l'original pendant qu'un lien occupe sa place.</summary>
    public string OriginalAsidePath { get; private set; } = string.Empty;

    public bool ContainerStarted { get; private set; }

    public bool ContainerReady { get; private set; }

    public bool TreeStarted { get; private set; }

    public bool PromoteStarted { get; private set; }

    public string? KnownFolderPrevious { get; private set; }

    public string? KnownFolderNew { get; private set; }

    public bool OriginalRenameStarted { get; private set; }

    public bool LinkStarted { get; private set; }

    public string? OriginalRestorePath { get; private set; }

    /// <summary>Au début du retour en arrière : la copie avait-elle déjà son nom final ?</summary>
    public bool RollbackOfPromoted { get; private set; }

    /// <summary>Clôture décidée alors que la destination était perdue.</summary>
    public bool RestoreOnClose { get; private set; }

    public bool IsClosed => Stage is MoveStage.Completed or MoveStage.RolledBack or MoveStage.Closed;

    public static MoveJobState Replay(IEnumerable<MoveRecord> records)
    {
        var state = new MoveJobState();
        foreach (var record in records)
        {
            state.Apply(record);
        }

        return state;
    }

    public void Apply(MoveRecord record)
    {
        UpdatedAt = record.At;
        switch (record.Event)
        {
            case MoveEvent.Planned:
                ApplyPlan(record.Plan ?? throw new InvalidOperationException("Journal sans plan."), record.At);
                break;
            case MoveEvent.ContainerIntent:
                Stage = MoveStage.Copying;
                ContainerStarted = true;
                break;
            case MoveEvent.ContainerDone:
                ContainerReady = true;
                break;
            case MoveEvent.TreeIntent:
                TreeStarted = true;
                break;
            case MoveEvent.ManifestExtended:
                foreach (var file in record.Files ?? [])
                {
                    AddFile(file);
                }

                _directories.AddRange(record.Directories ?? []);
                _links.AddRange(record.Links ?? []);
                break;
            case MoveEvent.CopyDone:
                var copied = File(record);
                copied.Status = JobFileStatus.Copied;
                copied.Size = record.Size ?? copied.Size;
                copied.LastWriteUtc = record.LastWriteUtc ?? copied.LastWriteUtc;
                copied.Fingerprint = record.Fingerprint;
                break;
            case MoveEvent.CopyDiscardIntent:
                File(record).Status = JobFileStatus.Pending;
                Stage = MoveStage.Copying;
                break;
            case MoveEvent.FileVanished:
                File(record).Status = JobFileStatus.Vanished;
                break;
            case MoveEvent.CopySetAside:
                _setAside.Add(record.Path ?? throw new InvalidOperationException("Journal incohérent : nom absent."));
                break;
            case MoveEvent.CopyCleared:
                var cleared = File(record);
                cleared.Fingerprint = null;
                cleared.Size = record.Size ?? cleared.Size;
                cleared.LastWriteUtc = record.LastWriteUtc ?? cleared.LastWriteUtc;
                break;
            case MoveEvent.Verified:
                Stage = MoveStage.Verified;
                break;
            case MoveEvent.PromoteIntent:
                PromoteStarted = true;
                DestinationPath = record.Path ?? DestinationPath;
                break;
            case MoveEvent.PromoteDone:
                Stage = MoveStage.Promoted;
                break;
            case MoveEvent.KnownFolderIntent:
                KnownFolderPrevious = record.Previous;
                KnownFolderNew = record.Path;
                break;
            case MoveEvent.OriginalRenameIntent:
                OriginalRenameStarted = true;
                break;
            case MoveEvent.LinkIntent:
                LinkStarted = true;
                break;
            case MoveEvent.OriginalRestoreIntent:
                OriginalRestorePath = record.Path;
                break;
            case MoveEvent.Switched:
                SwitchedAt ??= record.At;
                Stage = MoveStage.AwaitingConfirmation;
                break;
            case MoveEvent.DeletionStarted:
                Stage = MoveStage.DeletingOriginals;
                break;
            case MoveEvent.DeleteDone:
                File(record).Status = JobFileStatus.OriginalDeleted;
                File(record).WasAbsent = record.Absent ?? false;
                File(record).KeptReason = null;
                break;
            case MoveEvent.OriginalKept or MoveEvent.CopyKept:
                File(record).KeptReason = record.Issue?.Reason;
                break;
            case MoveEvent.Completed:
                Stage = MoveStage.Completed;
                break;
            case MoveEvent.RollbackStarted:
                Stage = MoveStage.RollingBack;
                RollbackOfPromoted = record.Promoted ?? false;
                break;
            case MoveEvent.CopyDeleteDone:
                File(record).Status = JobFileStatus.CopyDeleted;
                File(record).WasAbsent = record.Absent ?? false;
                File(record).KeptReason = null;
                break;
            case MoveEvent.RolledBack:
                Stage = MoveStage.RolledBack;
                break;
            case MoveEvent.ClosingStarted:
                Stage = MoveStage.Closing;
                RestoreOnClose = record.Restoring ?? false;
                break;
            case MoveEvent.Closed:
                Stage = MoveStage.Closed;
                break;
            case MoveEvent.ContainerRemoveIntent or MoveEvent.CopyIntent or MoveEvent.DeleteIntent
                or MoveEvent.DirectoriesDeleteIntent or MoveEvent.CopyDeleteIntent or MoveEvent.CopyDirectoriesDeleteIntent
                or MoveEvent.KnownFolderDone or MoveEvent.OriginalRenameDone or MoveEvent.LinkDone
                or MoveEvent.KnownFolderRestoreIntent or MoveEvent.KnownFolderRestoreDone or MoveEvent.LinkRemoveIntent or MoveEvent.LinkRemoveDone
                or MoveEvent.OriginalRestoreDone or MoveEvent.Noted or MoveEvent.PromoteRepaired:
                // L'état réel de ces étapes se lit sur le disque à la reprise, jamais ici.
                break;
            default:
                throw new InvalidOperationException("Événement de journal inconnu : " + record.Event);
        }

        if (record.Issue is { } issue && !_issues.Contains(issue)
            && record.Event is not (MoveEvent.OriginalKept or MoveEvent.CopyKept))
        {
            _issues.Add(issue);
        }
    }

    private void ApplyPlan(MovePlan plan, DateTimeOffset at)
    {
        _plan = plan;
        CreatedAt = at;
        DestinationPath = plan.DestinationPath;
        PartialPath = MoveNames.Partial(plan.DestinationPath, plan.JobId);
        OriginalAsidePath = MoveNames.OriginalAside(plan.SourcePath, plan.JobId);
        foreach (var file in plan.Files)
        {
            AddFile(file);
        }

        _directories.AddRange(plan.Directories);
        _links.AddRange(plan.SkippedLinks);
    }

    private void AddFile(ManifestFile file) =>
        _files.Add(new JobFile(_files.Count, file.RelativePath, file.Size, file.LastWriteUtc));

    private JobFile File(MoveRecord record) =>
        record.Index is { } index && index >= 0 && index < _files.Count
            ? _files[index]
            : throw new InvalidOperationException("Journal incohérent : fichier inconnu du manifeste.");
}
