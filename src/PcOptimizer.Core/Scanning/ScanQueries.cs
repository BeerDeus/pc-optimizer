namespace PcOptimizer.Core.Scanning;

public sealed record FolderEntry(FolderNode Folder, string Path, FileAdvice Advice);

public sealed record FileEntry(ScannedFile File, FileAdvice Advice);

/// <summary>Listes de l'écran « Espace disque », calculées sur un résultat d'analyse. Aucun accès disque.</summary>
public sealed class ScanQueries
{
    /// <summary>
    /// À partir de cette part, un sous-dossier explique à lui seul la taille de son parent : seul le sous-dossier est listé.
    /// </summary>
    public const double DominantChildShare = 0.9;

    public static TimeSpan DefaultOldAge { get; } = TimeSpan.FromDays(365);

    private readonly FileAdvisor _advisor;

    public ScanQueries(FileAdvisor advisor)
    {
        ArgumentNullException.ThrowIfNull(advisor);
        _advisor = advisor;
    }

    /// <summary>
    /// Les plus gros dossiers, du plus gros au plus petit. Le dossier de départ n'y figure pas, ni un dossier dont un
    /// seul sous-dossier porte au moins <see cref="DominantChildShare"/> de la taille. Un dossier et ses sous-dossiers
    /// peuvent donc apparaître ensemble seulement si chacun apprend quelque chose.
    /// </summary>
    public IReadOnlyList<FolderEntry> LargestFolders(FolderNode root, int count, bool includeSystem = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0)
        {
            return [];
        }

        // Exploration par taille décroissante : un enfant n'est jamais plus gros que son parent, donc les
        // premiers dossiers sortis sont les plus gros et on s'arrête dès que la liste est pleine.
        var result = new List<FolderEntry>(Math.Min(count, 1024));
        var candidates = new PriorityQueue<(FolderNode Folder, string Path), (long Size, string Path)>(LargestFirst.Instance);
        AddChildren(root, root.FullPath);
        while (result.Count < count && candidates.TryDequeue(out var candidate, out _))
        {
            var (folder, path) = candidate;
            var advice = _advisor.Advise(path, isFolder: true);
            if (advice.IsSystemItem && !includeSystem)
            {
                continue;
            }

            if (!folder.Children.Exists(c => c.SizeOnDisk >= folder.SizeOnDisk * DominantChildShare))
            {
                result.Add(new(folder, path, advice));
            }

            AddChildren(folder, path);
        }

        return result;

        void AddChildren(FolderNode folder, string path)
        {
            foreach (var child in folder.Children)
            {
                if (child.SizeOnDisk > 0)
                {
                    var childPath = path.EndsWith('\\') ? path + child.Name : path + '\\' + child.Name;
                    candidates.Enqueue((child, childPath), (child.SizeOnDisk, childPath));
                }
            }
        }
    }

    /// <summary>Fichiers qui occupent le plus de place. Les fichiers en ligne uniquement n'en occupent pas : ils sont écartés.</summary>
    public IReadOnlyList<FileEntry> LargestFiles(IEnumerable<ScannedFile> files, int count, bool includeSystem = true)
    {
        ArgumentNullException.ThrowIfNull(files);
        return Select(files, count, includeSystem);
    }

    /// <summary>
    /// Fichiers non modifiés depuis <paramref name="minimumAge"/>, du plus gros au plus petit.
    /// Critère expliqué à l'utilisateur par <see cref="ScanTexts.OldFilesHelp"/>.
    /// </summary>
    public IReadOnlyList<FileEntry> OldFiles(
        IEnumerable<ScannedFile> files, TimeSpan minimumAge, DateTimeOffset now, int count, bool includeSystem = false)
    {
        ArgumentNullException.ThrowIfNull(files);
        var limit = now - minimumAge;
        return Select(files.Where(f => f.LastWrite != default && f.LastWrite <= limit), count, includeSystem);
    }

    private List<FileEntry> Select(IEnumerable<ScannedFile> files, int count, bool includeSystem)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return [.. files
            .Where(f => f.SizeOnDisk > 0)
            .OrderByDescending(f => f.SizeOnDisk)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f => new FileEntry(f, _advisor.Advise(f.Path)))
            .Where(e => includeSystem || !e.Advice.IsSystemItem)
            .Take(count)];
    }

    private sealed class LargestFirst : IComparer<(long Size, string Path)>
    {
        public static LargestFirst Instance { get; } = new();

        public int Compare((long Size, string Path) x, (long Size, string Path) y)
        {
            var bySize = y.Size.CompareTo(x.Size);
            return bySize != 0 ? bySize : PathOrder.Compare(x.Path, y.Path);
        }
    }
}
