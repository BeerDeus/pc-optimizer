using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Simulation d'un déplacement : lit, compte et vérifie tout, ne modifie rien.</summary>
internal sealed class MovePlanner(
    IPathGuard guard,
    IPathResolver resolver,
    IMoveFileSystem files,
    IKnownFolderService knownFolders,
    IOneDriveDetector oneDrive,
    IGameDetector games,
    IStorageInventory storage,
    IFileUserInspector users,
    MovePolicy policy)
{
    private const int MaxListed = 5;
    private const int LongPath = 260;

    private readonly List<string> _blockers = [];
    private readonly List<string> _warnings = [];

    /// <param name="request">Demande de l'utilisateur.</param>
    /// <param name="openJobs">Déplacements non terminés, <c>null</c> si leur liste est illisible.</param>
    /// <param name="progress">Avancement.</param>
    /// <param name="cancellationToken">Arrêt à tout moment, sans conséquence.</param>
    public async Task<(MovePlan Plan, ActionRecap Recap)> PlanAsync(
        MoveRequest request,
        IReadOnlyList<MoveJob>? openJobs,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new(null, "Contrôle de l'emplacement"));
        var id = Guid.NewGuid();
        var draft = new MovePlan
        {
            JobId = id,
            Request = request,
            SourcePath = request.SourcePath,
            DestinationPath = request.DestinationDirectory,
            IsDirectory = true,
            Files = [],
            Directories = [],
        };

        if (Locate(request) is not var (source, entry) || Destination(request, source, entry.IsDirectory) is not { } destination)
        {
            return (draft, Recap(draft, null, null));
        }

        CheckKind(request, source);
        CheckOpenJobs(source, destination, openJobs);
        CheckOneDrive(source, destination);
        CheckOtherSync(source, destination);
        var snapshot = await storage.ReadAsync(cancellationToken).ConfigureAwait(false);
        CheckVolumes(request, source, destination, snapshot);
        await CheckGamesAsync(source, cancellationToken).ConfigureAwait(false);
        var sourceVolume = files.GetVolume(MoveNames.Parent(source));
        var destinationVolume = files.GetVolume(MoveNames.Parent(destination));
        if (sourceVolume is null || destinationVolume is null)
        {
            Block("Le numéro d'identification d'un des deux disques est illisible : impossible de garantir qu'il s'agira du même disque plus tard.");
        }

        if (_blockers.Count > 0)
        {
            // Inutile de parcourir des milliers de fichiers pour un déplacement déjà refusé.
            return (draft with { SourcePath = source, DestinationPath = destination, IsDirectory = entry.IsDirectory }, Recap(draft, null, null));
        }

        var tree = ScanContent(source, entry, progress, cancellationToken);
        if (tree is null)
        {
            return (draft with { SourcePath = source, DestinationPath = destination, IsDirectory = entry.IsDirectory }, Recap(draft, null, null));
        }

        CheckLinks(request, tree);
        var allocated = CheckAccess(source, entry.IsDirectory, tree, progress, cancellationToken);
        var total = tree.Files.Sum(f => f.Size);
        var cluster = Math.Max(1, destinationVolume!.ClusterSize);
        var needed = tree.Files.Sum(f => (f.Size + cluster - 1) / cluster * cluster)
            + ((long)cluster * tree.Directories.Count) + allocated.StreamBytes;
        if (MoveTargetAssessor.AssessSpace(needed + MoveTargetAssessor.Margin(needed), destinationVolume.FreeBytes) is { } notice)
        {
            Block(notice.Message);
        }

        CheckLength(source, destination, tree);
        var plan = new MovePlan
        {
            JobId = id,
            Request = request,
            SourcePath = source,
            DestinationPath = destination,
            IsDirectory = entry.IsDirectory,
            Files = tree.Files,
            Directories = tree.Directories,
            SkippedLinks = tree.Links,
            TotalBytes = total,
            SourceVolumeSerial = sourceVolume!.Serial,
            DestinationVolumeSerial = destinationVolume.Serial,
        };
        return (plan, Recap(plan, tree, allocated.Size));
    }

    private void Block(string message)
    {
        if (!_blockers.Contains(message))
        {
            _blockers.Add(message);
        }
    }

    private void Warn(string message)
    {
        if (!_warnings.Contains(message))
        {
            _warnings.Add(message);
        }
    }

    private bool Allowed(GuardVerdict verdict)
    {
        if (!verdict.IsAllowed)
        {
            Block(verdict.Message);
        }

        return verdict.IsAllowed;
    }

    private (string Source, MoveEntry Entry)? Locate(MoveRequest request)
    {
        if (request.Kind == MoveKind.KnownFolder)
        {
            if (request.KnownFolder is not { } known || request.LeaveLink)
            {
                Block("Demande incomplète : le dossier Windows à déplacer n'est pas précisé.");
                return null;
            }

            try
            {
                if (!string.Equals(knownFolders.GetPath(known), request.SourcePath, WindowsPath.Comparison))
                {
                    Block("L'emplacement de ce dossier a changé. Actualisez la liste, puis recommencez.");
                    return null;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Block("L'emplacement de ce dossier est illisible : " + e.Message);
                return null;
            }
        }

        if (!Allowed(guard.CheckMoveSource(request.SourcePath)))
        {
            return null;
        }

        try
        {
            if (WindowsPath.TryNormalize(request.SourcePath, out var asked) && files.Find(asked) is { IsLink: true })
            {
                Block("Cet élément est un lien vers un autre emplacement. Choisissez le vrai dossier.");
                return null;
            }

            if (!WindowsPath.TryNormalize(resolver.Resolve(request.SourcePath), out var source) || files.Find(source) is not { } entry)
            {
                Block("Cet élément n'existe plus.");
                return null;
            }

            if (MoveTree.Obstacle(entry) is { } obstacle)
            {
                Block(obstacle);
                return null;
            }

            if (request.LeaveLink && !entry.IsDirectory)
            {
                Block("Un lien ne peut être laissé que pour un dossier.");
                return null;
            }

            return (source, entry);
        }
        catch (MoveIOException e)
        {
            Block("Cet élément est illisible : " + e.Message);
            return null;
        }
    }

    private string? Destination(MoveRequest request, string source, bool isDirectory)
    {
        try
        {
            if (!WindowsPath.TryNormalize(resolver.Resolve(request.DestinationDirectory), out var directory))
            {
                Block("L'emplacement de destination n'est pas pris en charge.");
                return null;
            }

            if (!WindowsPath.IsRoot(directory))
            {
                if (files.Find(directory) is not { IsPlainDirectory: true } home)
                {
                    Block("Le dossier de destination n'existe pas.");
                    return null;
                }

                if (home.IsEncrypted)
                {
                    // Tout fichier créé ici serait chiffré avec la clé de cette session Windows, à l'insu de l'utilisateur.
                    Block("Le dossier de destination est chiffré par Windows : vos fichiers y deviendraient illisibles après une réinstallation. Choisissez un autre dossier.");
                    return null;
                }
            }

            var wanted = MoveNames.Join(directory, MoveNames.Leaf(source));
            if (WindowsPath.IsSameOrUnder(directory, source))
            {
                Block("La destination se trouve dans le dossier à déplacer.");
                return null;
            }

            if (WindowsPath.AreEqual(wanted, source))
            {
                Block("Cet élément est déjà à cet endroit.");
                return null;
            }

            // Le nom de l'élément peut être refusé à cet endroit (« D:\Windows ») même si le dossier est accepté.
            if (!Allowed(guard.CheckMoveDestination(wanted)))
            {
                return null;
            }

            if (!files.CanCreateIn(directory))
            {
                Block("Vous n'avez pas le droit d'écrire dans le dossier de destination.");
                return null;
            }

            var destination = MoveNames.FirstFree(files, wanted, isDirectory);
            if (!WindowsPath.AreEqual(destination, wanted))
            {
                Warn($"« {MoveNames.Leaf(wanted)} » existe déjà à cet endroit : la copie s'appellera « {MoveNames.Leaf(destination)} ». Rien n'est fusionné ni écrasé.");
            }

            return destination;
        }
        catch (MoveIOException e)
        {
            Block("Le dossier de destination est illisible : " + e.Message);
            return null;
        }
    }

    private void CheckKind(MoveRequest request, string source)
    {
        var folders = knownFolders.List();
        if (request.Kind == MoveKind.KnownFolder)
        {
            if (KnownFolderRules.Overlapping(source, folders.Where(f => f.Id != request.KnownFolder)) is { } nested)
            {
                Block($"Ce dossier et le dossier Windows « {nested.DisplayName} » sont l'un dans l'autre : les déplacer séparément les abîmerait.");
            }

            return;
        }

        if (KnownFolderRules.Contained(source, folders) is { } known)
        {
            Block($"Cet emplacement est ou contient le dossier Windows « {known.DisplayName} ». Déplacez-le depuis la liste des dossiers Windows, pour que Windows connaisse son nouvel emplacement.");
        }
    }

    private void CheckOpenJobs(string source, string destination, IReadOnlyList<MoveJob>? openJobs)
    {
        if (openJobs is null)
        {
            Block("La liste des déplacements en cours est illisible : impossible de vérifier que celui-ci n'en gêne pas un autre.");
            return;
        }

        foreach (var job in openJobs)
        {
            if (Overlaps(job, source) || Overlaps(job, destination))
            {
                Block("Un autre déplacement concerne déjà cet emplacement. Terminez-le d'abord : confirmez-le ou annulez-le.");
                return;
            }
        }
    }

    /// <summary>Vrai si ce chemin touche un emplacement utilisé par un déplacement ouvert.</summary>
    public static bool Overlaps(MoveJob job, string path)
    {
        string?[] used =
        [
            job.Plan.SourcePath,
            MoveNamesOrNull(job.Plan.SourcePath, job.Id),
            job.Plan.DestinationPath,
            job.CurrentDestinationPath,
        ];
        return used.Any(u => u is not null && WindowsPath.TryNormalize(u, out var other)
            && (WindowsPath.IsSameOrUnder(path, other) || WindowsPath.IsStrictlyUnder(other, path)));
    }

    private static string? MoveNamesOrNull(string source, Guid job) =>
        WindowsPath.TryNormalize(source, out var path) && !WindowsPath.IsRoot(path) ? MoveNames.OriginalAside(path, job) : null;

    private void CheckOneDrive(string source, string destination)
    {
        if (oneDrive.FindOneDriveRoot(source) is not null)
        {
            Block("Cet élément est dans votre dossier OneDrive. Le déplacer le supprimerait du nuage et de vos autres appareils : utilisez les réglages de OneDrive.");
        }

        if (oneDrive.FindOneDriveRoot(destination) is not null)
        {
            Block("La destination est dans votre dossier OneDrive : tout y serait envoyé en ligne. Choisissez un autre dossier.");
        }
    }

    private void CheckOtherSync(string source, string destination)
    {
        if (SyncFolders.Find(files, source) is { } from)
        {
            Warn($"« {from} » semble synchronisé avec un service en ligne (Dropbox, Google Drive…). Supprimer les originaux à la fin du déplacement les supprimera sans doute aussi en ligne et sur vos autres appareils. Changez plutôt l'emplacement dans les réglages de ce service.");
        }

        if (SyncFolders.Find(files, MoveNames.Parent(destination) is var home && WindowsPath.IsRoot(home) ? destination : home) is { } to)
        {
            Warn($"« {to} » semble synchronisé avec un service en ligne : vos fichiers y seront envoyés, y compris vers vos autres appareils.");
        }
    }

    private void CheckVolumes(MoveRequest request, string source, string destination, StorageSnapshot snapshot)
    {
        var from = snapshot.FindVolume(source);
        var to = snapshot.FindVolume(destination);
        if (from is null || to is null)
        {
            Block("Les informations d'un des deux disques sont illisibles.");
            return;
        }

        switch (snapshot.HealthOf(from))
        {
            case HealthState.Unhealthy:
                Block(MoveTargetAssessor.UnhealthySource);
                break;
            case HealthState.Warning:
                Warn("Le disque d'origine montre des signes d'usure. Faites une sauvegarde de vos fichiers importants.");
                break;
            case HealthState.Unknown:
                Warn("L'état de santé du disque d'origine est inconnu.");
                break;
            default:
                break;
        }

        foreach (var notice in MoveTargetAssessor.Assess(snapshot, from, to, request.Kind, policy))
        {
            if (notice.Level == TargetNoticeLevel.Blocking)
            {
                Block(notice.Message);
            }
            else
            {
                Warn(notice.Message);
            }
        }

        // Le profil est fermé aux autres comptes par des droits hérités, qui ne suivent pas les fichiers sur un autre disque.
        if (WindowsPath.TryNormalize(source, out var original) && WindowsPath.Segments(original) is [var top, ..]
            && string.Equals(top, "Users", WindowsPath.Comparison))
        {
            Warn("Sur ce disque, les autres comptes de ce PC pourront peut-être ouvrir ces fichiers : ils ne seront plus protégés par votre dossier personnel.");
        }
    }

    private async Task CheckGamesAsync(string source, CancellationToken cancellationToken)
    {
        foreach (var game in await games.DetectAsync(cancellationToken).ConfigureAwait(false))
        {
            if (WindowsPath.TryNormalize(game.InstallPath, out var path)
                && (WindowsPath.IsSameOrUnder(path, source) || WindowsPath.IsSameOrUnder(source, path)))
            {
                Block($"Le jeu « {game.Name} » est installé ici. {GameMoveGuide.Sentence(game.Launcher)}");
                return;
            }
        }
    }

    private MoveTree? ScanContent(
        string source, MoveEntry entry, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (!entry.IsDirectory)
        {
            var single = new MoveTree();
            single.Files.Add(new(entry.Name, entry.Size, entry.LastWriteUtc));
            return single;
        }

        try
        {
            var tree = MoveTree.Scan(
                files,
                source,
                directory =>
                {
                    progress?.Report(new(null, "Inventaire des fichiers", directory));
                    if (directory.Length > 0 && oneDrive.FindOneDriveRoot(MoveNames.Join(source, directory)) is not null)
                    {
                        Block("Ce dossier contient votre dossier OneDrive : il ne peut pas être déplacé.");
                    }
                },
                cancellationToken);
            foreach (var group in tree.Obstacles.GroupBy(o => o.Reason))
            {
                Block($"{group.Key} {Examples([.. group.Select(o => o.Item)])}");
            }

            return tree;
        }
        catch (MoveIOException e)
        {
            Block($"Un dossier est illisible, l'inventaire serait incomplet : {e.FilePath} ({e.Message})");
            return null;
        }
    }

    private void CheckLinks(MoveRequest request, MoveTree tree)
    {
        if (tree.Links.Count == 0)
        {
            return;
        }

        if (request.LeaveLink)
        {
            Block($"Ce dossier contient des liens vers d'autres emplacements : l'option « laisser un lien » n'est pas possible. {Examples(tree.Links)}");
        }
        else
        {
            Warn($"Des liens vers d'autres emplacements ne seront pas déplacés, ils restent à l'ancien emplacement. {Examples(tree.Links)}");
        }
    }

    /// <summary>Ouvre puis referme chaque fichier : mieux vaut découvrir un refus maintenant qu'au milieu de la copie.</summary>
    private (long? Size, long StreamBytes) CheckAccess(
        string source, bool isDirectory, MoveTree tree, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var denied = new List<string>();
        var locked = new List<string>();
        var unreadable = new List<string>();
        long? allocated = 0;
        long streams = 0;
        var hardLinks = 0;
        var hidden = 0;
        for (var i = 0; i < tree.Files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i % 100 == 0)
            {
                progress?.Report(new((double)i / tree.Files.Count, "Contrôle des droits et des fichiers ouverts", tree.Files[i].RelativePath));
            }

            var path = isDirectory ? MoveNames.Join(source, tree.Files[i].RelativePath) : source;
            var access = files.Probe(path);
            allocated += access.AllocatedSize;
            streams += access.AlternateStreamBytes;
            hardLinks += access.LinkCount > 1 ? 1 : 0;
            Sort(access.Problem, path);
        }

        if (isDirectory)
        {
            foreach (var directory in tree.Directories.Prepend(string.Empty))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = directory.Length == 0 ? source : MoveNames.Join(source, directory);
                var access = files.Probe(path);
                hidden += access.AlternateStreamBytes > 0 ? 1 : 0;
                Sort(access.Problem, path);
            }
        }

        if (hidden > 0)
        {
            Warn($"{Format.Count(hidden)} dossier(s) portent des informations cachées ajoutées par un programme : elles ne sont pas copiées, et ces dossiers resteront vides à l'ancien emplacement.");
        }

        if (denied.Count > 0)
        {
            Block($"Windows refuse l'accès à {Format.Count(denied.Count)} élément(s). {Examples(denied)}");
        }

        if (locked.Count > 0)
        {
            var programs = users.FindPrograms([.. locked.Take(50)]);
            Block(programs.Count > 0
                ? $"Fermez d'abord : {string.Join(", ", programs)}. Fichiers ouverts : {Examples(locked)}"
                : $"Des fichiers sont ouverts par un programme : fermez-le puis recommencez. {Examples(locked)}");
        }

        if (unreadable.Count > 0)
        {
            Block($"{Format.Count(unreadable.Count)} élément(s) illisible(s) ou disparu(s) pendant l'analyse. Recommencez. {Examples(unreadable)}");
        }

        if (hardLinks > 0)
        {
            Warn($"{Format.Count(hardLinks)} fichier(s) partagent leur contenu avec un autre emplacement (liens physiques) : ils deviendront des fichiers séparés, et l'espace libéré sera plus faible.");
        }

        return (allocated, streams);

        void Sort(MoveErrorKind? problem, string path)
        {
            switch (problem)
            {
                case null:
                    break;
                case MoveErrorKind.AccessDenied:
                    denied.Add(path);
                    break;
                case MoveErrorKind.InUse:
                    locked.Add(path);
                    break;
                default:
                    unreadable.Add(path);
                    break;
            }
        }
    }

    private void CheckLength(string source, string destination, MoveTree tree)
    {
        var growth = destination.Length - source.Length;
        if (growth > 0 && tree.Files.Any(f =>
            source.Length + 1 + f.RelativePath.Length < LongPath && destination.Length + 1 + f.RelativePath.Length >= LongPath))
        {
            Warn("Certains emplacements deviendront très longs : d'anciens programmes pourraient ne plus ouvrir ces fichiers. Un dossier de destination plus court l'évite.");
        }
    }

    internal static string Examples(IReadOnlyList<string> items)
    {
        var shown = string.Join(", ", items.Take(MaxListed).Select(i => $"« {i} »"));
        return items.Count > MaxListed ? $"{shown} et {Format.Count(items.Count - MaxListed)} autre(s)." : shown + ".";
    }

    private ActionRecap Recap(MovePlan plan, MoveTree? tree, long? allocated)
    {
        var name = MoveNames.Leaf(plan.Request.SourcePath.TrimEnd('\\', '/'));
        var lines = new List<RecapLine>();
        if (tree is not null)
        {
            lines.Add(new("De", plan.SourcePath));
            lines.Add(new("Vers", plan.DestinationPath));
            lines.Add(new("Contenu", $"{Format.Count(plan.Files.Count)} fichier(s), {Format.Size(plan.TotalBytes)}"));
            lines.Add(new("Pendant la copie", "Vos fichiers d'origine ne bougent pas. Chaque copie est relue et comparée."));
            lines.Add(new("Durée", "Inconnue à l'avance : l'avancement réel sera affiché, et vous pourrez annuler."));
            lines.Add(new("Ensuite", plan.Request.Kind == MoveKind.KnownFolder
                ? "Windows utilisera le nouvel emplacement."
                : plan.Request.LeaveLink
                    ? "Un lien à l'ancien emplacement mènera au nouveau. L'original est gardé à côté, sous un autre nom."
                    : "Les programmes qui utilisent l'ancien emplacement devront être réglés sur le nouveau."));
            lines.Add(new("Espace libéré", "Seulement après votre confirmation finale, qui supprimera les originaux."));
        }

        return new ActionRecap
        {
            Title = $"Déplacer « {name} »",
            Description = "Les fichiers sont copiés, vérifiés, puis mis en service au nouvel emplacement. Les originaux restent en place jusqu'à votre confirmation : d'ici là, vous pouvez revenir en arrière.",
            Lines = lines,
            EstimatedGainBytes = tree is null ? null : allocated,
            Risk = RiskLevel.Low,
            Reversibility = Reversibility.Reversible,
            Warnings = [.. _warnings],
            Blockers = [.. _blockers],
        };
    }
}
