using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Cleaning;

/// <summary>
/// Seul code qui supprime des fichiers à nettoyer. Il relit toujours le disque au moment d'agir : la liste montrée
/// à l'utilisateur ne sert jamais de liste de suppression. Chaque élément est ouvert, contrôlé sur son handle,
/// puis supprimé par ce même handle.
/// </summary>
public sealed class CleanupEngine
{
    private const int LargestItemCount = 20;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorDirectoryNotEmpty = 145;
    private const int ErrorUserMappedFile = 1224;

    private readonly ICleanupFileSystem _files;
    private readonly IPathGuard _guard;
    private readonly ISystemLocationsProvider _locations;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan> _uptime;

    /// <param name="uptime">Durée depuis le dernier démarrage de Windows ; lue sur le système par défaut.</param>
    public CleanupEngine(
        ICleanupFileSystem files,
        IPathGuard guard,
        ISystemLocationsProvider locations,
        TimeProvider? time = null,
        Func<TimeSpan>? uptime = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(locations);
        _files = files;
        _guard = guard;
        _locations = locations;
        _time = time ?? TimeProvider.System;
        _uptime = uptime ?? (static () => TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    private enum Admission
    {
        /// <summary>Volontairement conservé (trop récent) ou ignoré et compté.</summary>
        Left,
        File,
        Folder,
        Link,
    }

    private enum Removal
    {
        Deleted,

        /// <summary>Déjà disparu : rien à signaler.</summary>
        Gone,
        Left,
    }

    /// <param name="targets">Sous-ensemble des cibles de la catégorie ; <c>null</c> = toutes. La liste noire reste appliquée.</param>
    /// <exception cref="OperationCanceledException">Mesure annulée.</exception>
    public CleanupMeasure Measure(
        CleanupCategoryId category,
        IReadOnlyList<CleanupTarget>? targets,
        Action<CleanupStep>? progress,
        CancellationToken cancellationToken)
    {
        var run = new Context(category, AgeLimit(category), progress, cancellationToken);
        var largest = new PriorityQueue<CleanupItem, long>();
        var sharedFiles = new Dictionary<(uint, ulong), uint>();
        var pending = new Stack<(string Path, IReadOnlyList<CleanupEntry>? Items)>();
        foreach (var root in FindRoots(run, targets ?? CleanupTargets.For(category, _locations.Get())))
        {
            pending.Push((root.Path, root.Items));
        }

        while (pending.TryPop(out var folder))
        {
            if ((folder.Items ?? TryList(run, folder.Path)) is not { } entries)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Join(folder.Path, entry.Name);
                switch (Admit(run, path, entry))
                {
                    case Admission.Folder when TryEnter(run, path, entry, out _):
                        pending.Push((path, null));
                        break;
                    case Admission.File:
                        MeasureFile(run, path, entry, sharedFiles, largest);
                        break;
                    default:
                        break;
                }
            }
        }

        return new CleanupMeasure
        {
            Bytes = run.Bytes,
            Files = run.Files,
            Skipped = run.Skipped,
            LargestItems = [.. largest.UnorderedItems.Select(i => i.Element).OrderByDescending(i => i.SizeBytes)],
        };
    }

    /// <summary>
    /// Nettoie puis mesure à nouveau. L'annulation est prise en compte entre deux éléments et ne lève pas d'exception :
    /// ce qui a déjà été supprimé doit être rapporté.
    /// </summary>
    public CleanupRun Clean(
        CleanupCategoryId category,
        IReadOnlyList<CleanupTarget>? targets,
        Action<CleanupStep>? progress,
        CancellationToken cancellationToken)
    {
        var run = new Context(category, AgeLimit(category), progress, cancellationToken);
        var cancelled = false;
        try
        {
            foreach (var root in FindRoots(run, targets ?? CleanupTargets.For(category, _locations.Get())))
            {
                CleanRoot(run, root);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        return new CleanupRun
        {
            FreedBytes = run.Bytes,
            DeletedFiles = run.Files,
            DeletedFolders = run.Folders,
            Skipped = run.Skipped,
            IsCancelled = cancelled,
            IsVerified = cancelled ? null : Verify(run, targets, cancellationToken),
        };
    }

    /// <summary>
    /// Plus de 7 jours ET antérieur au dernier démarrage : ce qui a été créé depuis peut servir à un programme encore ouvert,
    /// même sur un PC allumé depuis des semaines.
    /// </summary>
    private DateTimeOffset? AgeLimit(CleanupCategoryId category)
    {
        if (category is not (CleanupCategoryId.UserTemp or CleanupCategoryId.WindowsTemp))
        {
            return null;
        }

        var uptime = _uptime();
        return _time.GetUtcNow() - (uptime > CleanupTargets.TempMinimumAge ? uptime : CleanupTargets.TempMinimumAge);
    }

    private bool? Verify(Context run, IReadOnlyList<CleanupTarget>? targets, CancellationToken cancellationToken)
    {
        try
        {
            var remaining = Measure(run.Category, targets, null, cancellationToken);
            return remaining.Files <= run.Skipped.Values.Sum();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private void CleanRoot(Context run, Root root)
    {
        if ((root.Items ?? TryList(run, root.Path)) is not { } entries)
        {
            return;
        }

        // Pile explicite : une arborescence piégée de milliers de niveaux ferait déborder une récursion.
        var stack = new Stack<Frame>();
        stack.Push(new Frame(root.Path, root.Self, entries));
        while (stack.TryPeek(out var frame))
        {
            run.CancellationToken.ThrowIfCancellationRequested();
            if (frame.Next < frame.Entries.Count)
            {
                CleanEntry(run, stack, frame, frame.Entries[frame.Next++]);
                continue;
            }

            stack.Pop();
            var removal = frame is { Self: { } self, HasRemainder: false, IsSelfDeletable: true }
                ? TryDelete(run, frame.Path, self, frame.HasDeleted)
                : Removal.Left;
            if (stack.TryPeek(out var parent))
            {
                parent.Record(removal);
            }
        }
    }

    private void CleanEntry(Context run, Stack<Frame> stack, Frame frame, CleanupEntry entry)
    {
        var path = Join(frame.Path, entry.Name);
        switch (Admit(run, path, entry))
        {
            case Admission.File or Admission.Link:
                frame.Record(TryDelete(run, path, entry, clearedInside: false));
                break;
            case Admission.Folder when TryEnter(run, path, entry, out var isDeletable) && TryList(run, path) is { } children:
                stack.Push(new Frame(path, entry, children, isDeletable));
                break;
            default:
                frame.Record(Removal.Left);
                break;
        }
    }

    /// <summary>Décision d'après la liste seule, avant d'ouvrir quoi que ce soit. Identique pour la mesure et le nettoyage.</summary>
    private Admission Admit(Context run, string path, CleanupEntry entry)
    {
        if (CleanupTargets.IsExcluded(run.Category, _locations.Get(), path))
        {
            return Admission.Left;
        }

        if (!_guard.CheckCleanupHandlePath(run.Category, path).IsAllowed)
        {
            return run.Skip(SkipReason.Protected);
        }

        if (entry.IsCloudOnly)
        {
            return run.Skip(SkipReason.Online);
        }

        if (entry.IsUnidentified)
        {
            return run.Skip(SkipReason.Unreadable);
        }

        if (entry.IsLink)
        {
            // Windows.old contient des liens de compatibilité : le lien est retiré, sa cible n'est jamais touchée.
            return run.Category == CleanupCategoryId.WindowsOld ? Admission.Link : run.Skip(SkipReason.Link);
        }

        if (entry.IsDirectory)
        {
            return Admission.Folder;
        }

        return run.IsOldEnough(entry.LastWrite) && run.IsOldEnough(entry.Created) ? Admission.File : Admission.Left;
    }

    /// <summary>
    /// Fichiers temporaires : un dossier créé ou apporté récemment appartient à un programme qui s'en sert peut-être encore,
    /// même si tout son contenu paraît ancien. On n'y entre pas.
    /// </summary>
    /// <param name="isDeletable">Relevé AVANT de vider le dossier, car le vider change ses dates.</param>
    private bool TryEnter(Context run, string path, CleanupEntry listed, out bool isDeletable)
    {
        isDeletable = true;
        if (!run.HasAgeRule)
        {
            return true;
        }

        isDeletable = false;
        if (!run.IsOldEnough(listed.Created))
        {
            return false;
        }

        try
        {
            using var handle = _files.Open(path, CleanupAccess.Inspect);
            if (!handle.IsDirectory || handle.IsLink)
            {
                run.Skip(SkipReason.Changed);
                return false;
            }

            if (!run.IsOldEnough(handle.Created))
            {
                return false;
            }

            // Changement récent sans ajout ni retrait à l'intérieur : le dossier a été renommé ou déplacé jusqu'ici.
            var isQuiet = run.IsOldEnough(handle.LastWrite);
            var isUnchanged = run.IsOldEnough(handle.Changed);
            isDeletable = isQuiet && isUnchanged;
            return isUnchanged || !isQuiet;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            run.Skip(e);
            return false;
        }
    }

    private void MeasureFile(
        Context run,
        string path,
        CleanupEntry entry,
        Dictionary<(uint, ulong), uint> sharedFiles,
        PriorityQueue<CleanupItem, long> largest)
    {
        long size;
        try
        {
            using var handle = _files.Open(path, CleanupAccess.Inspect);
            if (!run.IsOldEnough(handle.Changed))
            {
                return;
            }

            size = handle.SizeOnDisk;
            if (handle.LinkCount > 1)
            {
                // L'espace n'est libéré que si TOUS les noms du fichier sont dans ce qui sera supprimé.
                var seen = sharedFiles.GetValueOrDefault(handle.Identity) + 1;
                sharedFiles[handle.Identity] = seen;
                size = seen == handle.LinkCount ? size : 0;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            run.Skip(e);
            return;
        }

        run.Count(path, size);
        largest.Enqueue(new CleanupItem(path, size, entry.LastWrite), size);
        if (largest.Count > LargestItemCount)
        {
            largest.Dequeue();
        }
    }

    private Removal TryDelete(Context run, string path, CleanupEntry listed, bool clearedInside)
    {
        try
        {
            var isPlainFile = !listed.IsDirectory && !listed.IsLink;
            using var handle = _files.Open(path, isPlainFile ? CleanupAccess.DeleteFile : CleanupAccess.DeleteFolderOrLink);
            if (handle.IsCloudOnly)
            {
                return run.Leave(SkipReason.Online);
            }

            if (handle.IsDirectory != listed.IsDirectory || handle.IsLink != listed.IsLink
                || !WindowsPath.TryNormalize(handle.FinalPath, out var final) || !WindowsPath.AreEqual(final, path))
            {
                return run.Leave(SkipReason.Changed);
            }

            if (!_guard.CheckCleanupHandlePath(run.Category, handle.FinalPath).IsAllowed)
            {
                return run.Leave(SkipReason.Protected);
            }

            if (!listed.IsLink && (!run.IsOldEnough(handle.Created) || (!clearedInside && !run.IsOldEnough(handle.LastWrite))))
            {
                return run.Leave(SkipReason.Changed);
            }

            // Fichier ancien en apparence mais posé récemment : conservé comme tout élément récent, sans le signaler.
            if (!listed.IsLink && !clearedInside && !run.IsOldEnough(handle.Changed))
            {
                return Removal.Left;
            }

            var freed = isPlainFile && handle.LinkCount <= 1 ? handle.SizeOnDisk : 0;
            handle.Delete();
            if (isPlainFile)
            {
                run.Count(path, freed);
            }
            else
            {
                run.Folders++;
            }

            return Removal.Deleted;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return Removal.Gone;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            run.Skip(e);
            return Removal.Left;
        }
    }

    private List<Root> FindRoots(Context run, IReadOnlyList<CleanupTarget> targets)
    {
        var roots = new List<Root>();
        foreach (var target in targets)
        {
            if (!WindowsPath.TryNormalize(target.BaseDirectory, out var start))
            {
                run.Skip(SkipReason.Protected);
                continue;
            }

            List<(string Path, CleanupEntry? Entry)> folders = [(start, null)];
            if (!WindowsPath.IsRoot(start) && FindFolder(run, start) is null)
            {
                continue;
            }

            var folderSegments = target.Scope == CleanupScope.MatchingFile ? target.Segments.Count - 1 : target.Segments.Count;
            for (var i = 0; i < folderSegments; i++)
            {
                folders = [.. folders.SelectMany(f => Descend(run, f.Path, target.Segments[i]))];
            }

            foreach (var (path, entry) in folders)
            {
                AddRoot(run, roots, target, path, entry);
            }
        }

        // Deux motifs peuvent désigner un dossier et l'un de ses sous-dossiers : il ne doit être compté qu'une fois.
        return [.. roots.Where(r => r.Items is not null || !roots.Exists(o => o.Items is null && WindowsPath.IsStrictlyUnder(r.Path, o.Path)))];
    }

    private void AddRoot(Context run, List<Root> roots, CleanupTarget target, string path, CleanupEntry? entry)
    {
        // Contrôle complet, liens des dossiers parents résolus : un dossier déporté ailleurs est signalé dès l'analyse.
        var probe = target.Scope switch
        {
            CleanupScope.FolderAndContents => path,
            CleanupScope.MatchingFile => Join(path, target.Segments[^1].Replace("*", "0", StringComparison.Ordinal)),
            _ => Join(path, "x"),
        };
        if (!_guard.CheckCleanup(run.Category, probe).IsAllowed)
        {
            run.Skip(SkipReason.Relocated);
            return;
        }

        if (target.Scope != CleanupScope.MatchingFile)
        {
            if (!roots.Exists(r => r.Items is null && WindowsPath.AreEqual(r.Path, path)))
            {
                roots.Add(new Root(path, target.Scope == CleanupScope.FolderAndContents ? entry : null, null));
            }

            return;
        }

        if (TryList(run, path) is { } entries)
        {
            roots.Add(new Root(path, null,
                [.. entries.Where(e => !e.IsDirectory && CleanupTargets.SegmentMatches(target.Segments[^1], e.Name))]));
        }
    }

    private IEnumerable<(string Path, CleanupEntry? Entry)> Descend(Context run, string folder, string pattern)
    {
        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            var path = Join(folder, pattern);
            return FindFolder(run, path) is { } entry ? [(path, entry)] : [];
        }

        return (TryList(run, folder) ?? [])
            .Where(e => e is { IsDirectory: true, IsLink: false, IsCloudOnly: false } && CleanupTargets.SegmentMatches(pattern, e.Name))
            .Select(e => (Join(folder, e.Name), (CleanupEntry?)e));
    }

    private CleanupEntry? FindFolder(Context run, string path)
    {
        try
        {
            var entry = _files.Find(path);
            if (entry is { IsLink: true } or { IsCloudOnly: true })
            {
                run.Skip(entry.IsLink ? SkipReason.Relocated : SkipReason.Online);
                return null;
            }

            return entry is { IsDirectory: true } ? entry : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            run.Skip(e);
            return null;
        }
    }

    private IReadOnlyList<CleanupEntry>? TryList(Context run, string directory)
    {
        run.CancellationToken.ThrowIfCancellationRequested();
        try
        {
            var folder = _files.List(directory);
            if (!WindowsPath.TryNormalize(folder.FinalPath, out var final) || !WindowsPath.AreEqual(final, directory))
            {
                run.Skip(SkipReason.Relocated);
                return null;
            }

            return folder.Entries;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            run.Skip(e);
            return null;
        }
    }

    private static string Join(string folder, string name) => folder.EndsWith('\\') ? folder + name : folder + '\\' + name;

    /// <param name="Self">Le dossier lui-même s'il doit disparaître avec son contenu.</param>
    /// <param name="Items">Fichiers précis à traiter, ou <c>null</c> pour tout le contenu.</param>
    private sealed record Root(string Path, CleanupEntry? Self, IReadOnlyList<CleanupEntry>? Items);

    private sealed class Frame(string path, CleanupEntry? self, IReadOnlyList<CleanupEntry> entries, bool isSelfDeletable = true)
    {
        public string Path { get; } = path;

        public CleanupEntry? Self { get; } = self;

        public IReadOnlyList<CleanupEntry> Entries { get; } = entries;

        public bool IsSelfDeletable { get; } = isSelfDeletable;

        public int Next { get; set; }

        public bool HasDeleted { get; private set; }

        public bool HasRemainder { get; private set; }

        public void Record(Removal removal)
        {
            HasDeleted |= removal == Removal.Deleted;
            HasRemainder |= removal == Removal.Left;
        }
    }

    private sealed class Context(
        CleanupCategoryId category, DateTimeOffset? limit, Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        private long _lastReport;

        public CleanupCategoryId Category { get; } = category;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public Dictionary<SkipReason, int> Skipped { get; } = [];

        public int Files { get; private set; }

        public int Folders { get; set; }

        public long Bytes { get; private set; }

        public bool HasAgeRule => limit is not null;

        /// <summary>Toujours vrai pour une catégorie sans règle d'âge ; une date inconnue compte comme récente.</summary>
        public bool IsOldEnough(DateTimeOffset? date) => limit is null || date < limit;

        public void Count(string path, long bytes)
        {
            Files++;
            Bytes += bytes;
            var now = Environment.TickCount64;
            if (progress is not null && now - _lastReport >= 100)
            {
                _lastReport = now;
                progress(new CleanupStep(Files, Bytes, path));
            }
        }

        public Admission Skip(SkipReason reason)
        {
            Skipped[reason] = Skipped.GetValueOrDefault(reason) + 1;
            return Admission.Left;
        }

        public Removal Leave(SkipReason reason)
        {
            Skip(reason);
            return Removal.Left;
        }

        public void Skip(Exception error)
        {
            switch (error)
            {
                case FileNotFoundException or DirectoryNotFoundException:
                    return;
                case UnauthorizedAccessException:
                    Skip(SkipReason.Denied);
                    return;
                default:
                    Skip((error.HResult & 0xFFFF) switch
                    {
                        ErrorSharingViolation or ErrorLockViolation or ErrorUserMappedFile => SkipReason.InUse,
                        ErrorDirectoryNotEmpty => SkipReason.Changed,
                        _ => SkipReason.Unreadable,
                    });
                    return;
            }
        }
    }
}
