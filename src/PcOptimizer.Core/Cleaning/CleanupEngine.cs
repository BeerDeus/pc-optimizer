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

    public CleanupEngine(ICleanupFileSystem files, IPathGuard guard, ISystemLocationsProvider locations, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(locations);
        _files = files;
        _guard = guard;
        _locations = locations;
        _time = time ?? TimeProvider.System;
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
        var run = new Context(category, _time, progress, cancellationToken);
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
                    case Admission.Folder:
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
        var run = new Context(category, _time, progress, cancellationToken);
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
            var removal = frame.Self is { } self && !frame.HasRemainder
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
            case Admission.Folder when TryList(run, path) is { } children:
                stack.Push(new Frame(path, entry, children));
                break;
            default:
                frame.Record(Removal.Left);
                break;
        }
    }

    /// <summary>Décision d'après la liste seule, avant d'ouvrir quoi que ce soit. Identique pour la mesure et le nettoyage.</summary>
    private Admission Admit(Context run, string path, CleanupEntry entry)
    {
        if (!_guard.CheckCleanupHandlePath(run.Category, path).IsAllowed)
        {
            return run.Skip(SkipReason.Protected);
        }

        if (entry.IsCloudOnly)
        {
            return run.Skip(SkipReason.Online);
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

        return run.IsOldEnough(entry.LastWrite, entry.Created) ? Admission.File : Admission.Left;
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
        // Un dossier trop récent est conservé ; vider son contenu a changé sa date, celle de la liste fait donc foi.
        if (!listed.IsLink && !run.IsOldEnough(listed.LastWrite, listed.Created))
        {
            return Removal.Left;
        }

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

            var lastWrite = clearedInside ? listed.LastWrite : handle.LastWrite;
            if (!listed.IsLink && !run.IsOldEnough(lastWrite, handle.Created))
            {
                return run.Leave(SkipReason.Changed);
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
            return _files.List(directory);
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

    private sealed class Frame(string path, CleanupEntry? self, IReadOnlyList<CleanupEntry> entries)
    {
        public string Path { get; } = path;

        public CleanupEntry? Self { get; } = self;

        public IReadOnlyList<CleanupEntry> Entries { get; } = entries;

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
        CleanupCategoryId category, TimeProvider time, Action<CleanupStep>? progress, CancellationToken cancellationToken)
    {
        private readonly DateTimeOffset? _limit =
            category is CleanupCategoryId.UserTemp or CleanupCategoryId.WindowsTemp
                ? time.GetUtcNow() - CleanupTargets.TempMinimumAge
                : null;

        private long _lastReport;

        public CleanupCategoryId Category { get; } = category;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public Dictionary<SkipReason, int> Skipped { get; } = [];

        public int Files { get; private set; }

        public int Folders { get; set; }

        public long Bytes { get; private set; }

        /// <summary>Un fichier extrait d'une archive garde sa vieille date d'écriture : la création compte aussi.</summary>
        public bool IsOldEnough(DateTimeOffset lastWrite, DateTimeOffset created) =>
            _limit is not { } limit || (lastWrite < limit && created < limit);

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
