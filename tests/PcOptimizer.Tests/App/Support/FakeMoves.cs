using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Déplacements fictifs : aucun fichier n'est lu, copié ni supprimé.</summary>
internal sealed class FakeMoves : IMoveService, IGameDetector
{
    private const long Mo = 1024L * 1024;
    private const long Go = 1024 * Mo;
    private static readonly DateTimeOffset Date = new(2026, 3, 13, 21, 4, 0, TimeSpan.Zero);

    public List<MoveJob> Jobs { get; } = [];

    public Exception? JobsError { get; set; }

    public Exception? SimulateError { get; set; }

    public IReadOnlyList<string> Blockers { get; set; } = [];

    public List<MoveRequest> Requests { get; } = [];

    public List<string> Actions { get; } = [];

    public IReadOnlyList<MoveTarget> Targets { get; set; } = AllTargets;

    public IReadOnlyList<InstalledGame> Installed { get; set; } =
    [
        new(GameLauncher.Steam, "Farming Simulator 22", @"C:\Program Files (x86)\Steam\steamapps\common\Farming Simulator 22", 34 * Go, true),
        new(GameLauncher.Steam, "Stardew Valley", @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley", 612 * Mo, true),
        new(GameLauncher.Epic, "Rocket League", @"C:\Program Files\Epic Games\rocketleague", null, true),
        new(GameLauncher.Steam, "Portal 2", @"D:\SteamLibrary\steamapps\common\Portal 2", 12 * Go, false),
    ];

    public static MoveJob Awaiting { get; } = Known(Job(MoveStage.AwaitingConfirmation, @"C:\Users\Camille\Pictures", @"D:\Pictures", 68 * Go), KnownFolderId.Pictures) with
    {
        CanRollBack = true,
        CopiedBytes = 68 * Go,
    };

    public static MoveJob Interrupted { get; } = Job(MoveStage.Copying, @"C:\Users\Camille\Films de vacances", @"D:\Films de vacances", 41 * Go) with
    {
        CanRollBack = true,
        CanResume = true,
        WasInterrupted = true,
        CopiedBytes = 17 * Go,
    };

    public static MoveJob Deleting { get; } = Known(Job(MoveStage.DeletingOriginals, @"C:\Users\Camille\Music", @"D:\Music", 5 * Go), KnownFolderId.Music) with
    {
        CanResume = true,
        WasInterrupted = true,
        KeptFiles = [new("Playlist.m3u", "Modifié depuis la copie : l'original est gardé.")],
    };

    public static MoveJob Damaged { get; } = Job(MoveStage.Planned, "inconnu", "inconnu", 0) with
    {
        WasInterrupted = true,
        CanClose = true,
        Problem = "Le journal de ce déplacement est abîmé. Vos fichiers sont à l'ancien emplacement, au nouveau, ou aux deux : ne supprimez rien avant d'avoir comparé les deux dossiers.",
    };

    private static IReadOnlyList<MoveTarget> AllTargets { get; } =
    [
        new(
            new VolumeInfo { Root = @"D:\", Label = "Données", FileSystem = "NTFS", Kind = VolumeKind.Fixed, TotalBytes = 466 * Go, FreeBytes = 287 * Go, DiskNumbers = [0] },
            new PhysicalDisk { Number = 0, Media = MediaKind.Hdd },
            [
                new(TargetNoticeLevel.Warning, "Ce disque et C: sont sur le même disque physique : cela libère C:, mais ne protège pas vos fichiers d'une panne et n'accélère rien."),
                new(TargetNoticeLevel.Warning, "Disque dur classique (lent) : ces fichiers s'ouvriront plus lentement que depuis un SSD."),
            ]),
        new(
            new VolumeInfo { Root = @"E:\", FileSystem = "exFAT", Kind = VolumeKind.Removable, TotalBytes = 57 * Go, FreeBytes = 6 * Go, DiskNumbers = [1] },
            new PhysicalDisk { Number = 1, IsRemovable = true },
            [new(TargetNoticeLevel.Blocking, "Format exFAT : il ne conserve pas tous les droits et informations de vos fichiers. Il faut un disque au format NTFS ou ReFS.")]),
    ];

    public IReadOnlyList<KnownFolder> Folders { get; set; } =
    [
        Folder(KnownFolderId.Desktop, "Bureau", @"C:\Users\Camille\OneDrive\Bureau") with
        {
            IsOneDriveRedirected = true,
            BlockedReason = "Ce dossier est synchronisé par OneDrive. Le déplacer casserait la synchronisation : utilisez les réglages de OneDrive.",
        },
        Folder(KnownFolderId.Documents, "Documents", @"C:\Users\Camille\Documents"),
        Folder(KnownFolderId.Downloads, "Téléchargements", @"C:\Users\Camille\Downloads"),
        Folder(KnownFolderId.Music, "Musique", @"D:\Musique") with { IsOnSystemDrive = false },
        Folder(KnownFolderId.Pictures, "Images", @"C:\Users\Camille\Pictures"),
        Folder(KnownFolderId.Videos, "Vidéos", @"C:\Users\Camille\Videos"),
    ];

    public IReadOnlyList<KnownFolder> ListKnownFolders() => Folders;

    public Task<IReadOnlyList<MoveTarget>> ListTargetsAsync(string sourcePath, CancellationToken cancellationToken) => Task.FromResult(Targets);

    public Task<Simulation<MovePlan>> SimulateAsync(MoveRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (SimulateError is not null)
        {
            throw SimulateError;
        }

        var leaf = request.SourcePath[(request.SourcePath.LastIndexOf('\\') + 1)..];
        var destination = request.DestinationDirectory.TrimEnd('\\') + '\\' + leaf;
        var plan = Job(MoveStage.Planned, request.SourcePath, destination, 116 * Go).Plan with { Request = request };
        return Task.FromResult(new Simulation<MovePlan>(plan, new ActionRecap
        {
            Title = $"Déplacer {leaf}",
            Description = "Les fichiers sont copiés puis relus. Les originaux restent en place jusqu'à votre confirmation.",
            Lines =
            [
                new("De", request.SourcePath),
                new("Vers", destination),
                new("Contenu", "2 140 fichiers, 116 Go"),
            ],
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Reversible,
            Warnings = ["L'espace n'est libéré qu'après votre confirmation : gardez les deux exemplaires le temps de vérifier."],
            Blockers = Blockers,
        }));
    }

    public Task<ExecutionReport> ExecuteAsync(ConfirmedPlan<MovePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var move = plan.Consume();
        Actions.Add("copier");
        Jobs.Add(Job(MoveStage.AwaitingConfirmation, move.SourcePath, move.DestinationPath, move.TotalBytes) with { CanRollBack = true });
        return Task.FromResult(Done("Déplacement"));
    }

    public Task<IReadOnlyList<MoveJob>> ListOpenJobsAsync(CancellationToken cancellationToken) =>
        JobsError is null ? Task.FromResult<IReadOnlyList<MoveJob>>([.. Jobs]) : Task.FromException<IReadOnlyList<MoveJob>>(JobsError);

    public Task<ExecutionReport> ResumeAsync(Guid jobId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) => Finish(jobId, "reprendre");

    public Task<Simulation<FinalizePlan>> SimulateFinalizeAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.FromResult(new Simulation<FinalizePlan>(new FinalizePlan(jobId), new ActionRecap
        {
            Title = "Confirmer le déplacement et supprimer les originaux",
            Description = "Vérifiez d'abord que tout s'ouvre bien au nouvel emplacement. Les originaux sont supprimés définitivement, sans passer par la corbeille.",
            Lines = [new("Copie conservée", @"D:\Pictures"), new("Originaux supprimés", @"C:\Users\Camille\Pictures", RiskLevel.Medium)],
            EstimatedGainBytes = 68 * Go,
            Risk = RiskLevel.Medium,
            Reversibility = Reversibility.Irreversible,
        }));

    public Task<ExecutionReport> FinalizeAsync(ConfirmedPlan<FinalizePlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        Finish(plan.Consume().JobId, "confirmer");

    public Task<Simulation<RollbackPlan>> SimulateRollbackAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.FromResult(new Simulation<RollbackPlan>(new RollbackPlan(jobId), new ActionRecap
        {
            Title = "Revenir à l'ancien emplacement",
            Description = "L'ancien emplacement est remis en service, puis la copie est retirée.",
        }));

    public Task<ExecutionReport> RollbackAsync(ConfirmedPlan<RollbackPlan> plan, IProgress<OperationProgress>? progress, CancellationToken cancellationToken) =>
        Finish(plan.Consume().JobId, "revenir");

    public Task<Simulation<ClosePlan>> SimulateCloseAsync(Guid jobId, CancellationToken cancellationToken) =>
        Task.FromResult(new Simulation<ClosePlan>(new ClosePlan(jobId), new ActionRecap
        {
            Title = "Retirer ce déplacement de la liste",
            Description = "Aucun fichier n'est supprimé.",
        }));

    public Task<ExecutionReport> CloseAsync(ConfirmedPlan<ClosePlan> plan, CancellationToken cancellationToken) => Finish(plan.Consume().JobId, "retirer");

    public Task<IReadOnlyList<InstalledGame>> DetectAsync(CancellationToken cancellationToken) => Task.FromResult(Installed);

    private static MoveJob Known(MoveJob job, KnownFolderId folder) =>
        job with { Plan = job.Plan with { Request = job.Plan.Request with { Kind = MoveKind.KnownFolder, KnownFolder = folder } } };

    private static KnownFolder Folder(KnownFolderId id, string name, string path) =>
        new() { Id = id, DisplayName = name, CurrentPath = path, IsOnSystemDrive = true };

    private static MoveJob Job(MoveStage stage, string source, string destination, long bytes)
    {
        var id = Guid.NewGuid();
        return new MoveJob
        {
            Id = id,
            Stage = stage,
            CreatedAt = Date,
            UpdatedAt = Date,
            Plan = new MovePlan
            {
                JobId = id,
                Request = new MoveRequest { Kind = MoveKind.UserItem, SourcePath = source, DestinationDirectory = @"D:\" },
                SourcePath = source,
                DestinationPath = destination,
                IsDirectory = true,
                Files = [],
                Directories = [],
                TotalBytes = bytes,
            },
        };
    }

    private Task<ExecutionReport> Finish(Guid id, string action)
    {
        Actions.Add(action);
        Jobs.RemoveAll(j => j.Id == id);
        return Task.FromResult(Done("Déplacement"));
    }

    private static ExecutionReport Done(string title) => new()
    {
        Title = title,
        Outcome = ActionOutcome.Succeeded,
        Summary = "Terminé.",
        Verification = new(VerificationState.Verified, "Vérifié."),
    };
}
