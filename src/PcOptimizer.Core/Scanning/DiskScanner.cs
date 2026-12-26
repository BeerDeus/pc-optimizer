using System.Collections.Concurrent;
using System.Diagnostics;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Scanning;

/// <summary>
/// Parcourt un disque en lecture seule. N'ouvre aucun fichier, ne suit aucun lien et ne liste pas les dossiers
/// dont le contenu est en ligne.
/// </summary>
public sealed class DiskScanner : IDiskScanner
{
    private readonly IDirectoryEnumerator _enumerator;
    private readonly int _workers;

    public DiskScanner(IDirectoryEnumerator enumerator)
        : this(enumerator, Math.Clamp(Environment.ProcessorCount, 4, 8))
    {
    }

    internal DiskScanner(IDirectoryEnumerator enumerator, int workers)
    {
        ArgumentNullException.ThrowIfNull(enumerator);
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        _enumerator = enumerator;
        _workers = workers;
    }

    /// <exception cref="UnauthorizedAccessException">Le dossier de départ est refusé.</exception>
    /// <exception cref="IOException">Le dossier de départ est illisible.</exception>
    public Task<ScanResult> ScanAsync(ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!WindowsPath.TryNormalize(options.Root, out var root))
        {
            throw new ArgumentException("Dossier de départ invalide.", nameof(options));
        }

        return Task.Run(() => RunAsync(root, options, progress, cancellationToken), cancellationToken);
    }

    private async Task<ScanResult> RunAsync(
        string root, ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var session = new Session(_enumerator, root, options, progress, cancellationToken);
        var workers = new Task[_workers];
        for (var i = 0; i < workers.Length; i++)
        {
            // Appels système bloquants : des threads dédiés n'épuisent pas la réserve commune.
            workers[i] = Task.Factory.StartNew(
                session.Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        var all = Task.WhenAll(workers);
        _ = all.ContinueWith(
            static (task, state) =>
            {
                // Après une annulation, plus personne n'attend ces tâches : l'erreur éventuelle est sans objet.
                _ = task.Exception;
                ((Session)state!).Dispose();
            },
            session,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // Une tâche peut être bloquée par un disque lent : l'annulation n'attend pas qu'elle rende la main.
        await all.WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return session.Complete();
    }

    private readonly record struct WorkItem(FolderNode Node, string Path);

    /// <summary>État d'UNE analyse, partagé par ses tâches.</summary>
    private sealed class Session : IDisposable
    {
        private const int CancellationCheckInterval = 4096;
        private static readonly long ReportInterval = Stopwatch.Frequency / 10;

        private readonly IDirectoryEnumerator _enumerator;
        private readonly ScanOptions _options;
        private readonly IProgress<ScanProgress>? _progress;
        private readonly CancellationToken _cancellation;
        private readonly CancellationTokenSource _stop;
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly FolderNode _root;

        // Dernier arrivé, premier servi : la file reste courte même sur un disque très large.
        private readonly BlockingCollection<WorkItem> _queue = new(new ConcurrentStack<WorkItem>());
        private readonly FileOwnerMap _owners = new();
        private readonly ConcurrentBag<List<ScannedFile>> _tracked = [];
        private readonly ConcurrentBag<List<(FolderNode Folder, long Size)>> _transfers = [];
        private long _pending = 1;
        private long _filesSeen;
        private long _bytesSeen;
        private long _cloudBytes;
        private long _hardlinkBytes;
        private int _denied;
        private int _unreadable;
        private long _lastReport;

        public Session(
            IDirectoryEnumerator enumerator, string root, ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken cancellation)
        {
            _enumerator = enumerator;
            _options = options;
            _progress = progress;
            _cancellation = cancellation;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            _lastReport = _started;
            _root = new FolderNode { Name = root };
            _queue.Add(new(_root, root), CancellationToken.None);
        }

        public void Work()
        {
            var tracked = new List<ScannedFile>();
            var transfers = new List<(FolderNode, long)>();
            _tracked.Add(tracked);
            _transfers.Add(transfers);
            try
            {
                foreach (var item in _queue.GetConsumingEnumerable(_stop.Token))
                {
                    Visit(item, tracked, transfers);
                    if (Interlocked.Decrement(ref _pending) == 0)
                    {
                        _queue.CompleteAdding();
                    }

                    ReportIfDue(item.Path);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                // Annulation, ou erreur d'une autre tâche : RunAsync lève l'exception voulue.
            }
            catch
            {
                _stop.Cancel();
                throw;
            }
        }

        public ScanResult Complete()
        {
            foreach (var (folder, size) in _transfers.SelectMany(t => t))
            {
                folder.OwnFilesSize -= size;
            }

            Aggregate();
            var files = SelectFiles();
            _cancellation.ThrowIfCancellationRequested();
            _progress?.Report(new(_options.VolumeUsedBytes is > 0 ? 1 : null, _filesSeen, _bytesSeen, null));
            return new ScanResult
            {
                Root = _root,
                Files = files,
                TotalFiles = _root.FileCount,
                TotalSizeOnDisk = _root.SizeOnDisk,
                CloudOnlyLogicalBytes = _cloudBytes,
                HardlinkSavedBytes = _hardlinkBytes,
                DeniedFolders = _denied,
                UnreadableFolders = _unreadable,
                VolumeUsedBytes = _options.VolumeUsedBytes,
                Elapsed = Stopwatch.GetElapsedTime(_started),
            };
        }

        public void Dispose()
        {
            _queue.Dispose();
            _stop.Dispose();
        }

        private void Visit(WorkItem item, List<ScannedFile> tracked, List<(FolderNode, long)> transfers)
        {
            var (node, path) = item;
            if (TryList(node, path) is not { } entries)
            {
                return;
            }

            long files = 0, bytes = 0, newBytes = 0, cloud = 0, saved = 0;
            for (var i = 0; i < entries.Count; i++)
            {
                if (i % CancellationCheckInterval == 0)
                {
                    _stop.Token.ThrowIfCancellationRequested();
                }

                var entry = entries[i];
                if (entry.IsLink)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    var child = new FolderNode { Name = entry.Name, Parent = node };
                    node.Children.Add(child);
                    if (!entry.IsCloudOnly)
                    {
                        Interlocked.Increment(ref _pending);
                        _queue.Add(new(child, Join(path, entry.Name)), _stop.Token);
                    }

                    continue;
                }

                files++;
                if (entry.IsCloudOnly)
                {
                    cloud += Math.Max(0, entry.LogicalSize - entry.SizeOnDisk);
                }

                if (Math.Max(entry.LogicalSize, entry.SizeOnDisk) >= _options.TrackedFileMinBytes)
                {
                    tracked.Add(new(
                        Join(path, entry.Name), entry.LogicalSize, entry.SizeOnDisk, entry.LastWrite, entry.FileId, entry.IsCloudOnly));
                }

                if (entry.FileId == 0 || entry.SizeOnDisk == 0)
                {
                    bytes += entry.SizeOnDisk;
                    newBytes += entry.SizeOnDisk;
                    continue;
                }

                switch (_owners.Register(entry.FileId, entry.SizeOnDisk, node, path, out var previous, out var previousSize))
                {
                    case OwnerOutcome.First:
                        bytes += entry.SizeOnDisk;
                        newBytes += entry.SizeOnDisk;
                        break;
                    case OwnerOutcome.AlreadyCounted:
                        saved += entry.SizeOnDisk;
                        break;
                    case OwnerOutcome.TakenOver:
                        // L'ancien dossier est peut-être en cours de traitement ailleurs : correction après coup.
                        bytes += entry.SizeOnDisk;
                        saved += previousSize;
                        transfers.Add((previous!, previousSize));
                        break;
                }
            }

            node.Children.TrimExcess();
            node.FileCount = files;
            node.OwnFilesSize = bytes;
            Interlocked.Add(ref _filesSeen, files);
            Interlocked.Add(ref _bytesSeen, newBytes);
            Interlocked.Add(ref _cloudBytes, cloud);
            Interlocked.Add(ref _hardlinkBytes, saved);
        }

        private IReadOnlyList<RawEntry>? TryList(FolderNode node, string path)
        {
            try
            {
                return _enumerator.List(path);
            }
            catch (UnauthorizedAccessException) when (node.Parent is not null)
            {
                node.AccessDenied = true;
                Interlocked.Increment(ref _denied);
            }
            catch (Exception e) when (node.Parent is not null && e is FileNotFoundException or DirectoryNotFoundException)
            {
                // Dossier supprimé depuis que son parent a été listé : il n'occupe plus rien.
            }
            catch (IOException) when (node.Parent is not null)
            {
                Interlocked.Increment(ref _unreadable);
            }

            return null;
        }

        private void ReportIfDue(string currentFolder)
        {
            if (_progress is null)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var last = Interlocked.Read(ref _lastReport);
            if (now - last < ReportInterval
                || Interlocked.CompareExchange(ref _lastReport, now, last) != last
                || _cancellation.IsCancellationRequested)
            {
                return;
            }

            var bytes = Interlocked.Read(ref _bytesSeen);
            double? fraction = _options.VolumeUsedBytes is > 0 and { } used ? Math.Min(1, (double)bytes / used) : null;
            _progress.Report(new(fraction, Interlocked.Read(ref _filesSeen), bytes, currentFolder));
        }

        private void Aggregate()
        {
            // Parents avant enfants, puis relecture à l'envers : aucun risque de débordement de pile.
            var order = new List<FolderNode> { _root };
            for (var i = 0; i < order.Count; i++)
            {
                order.AddRange(order[i].Children);
            }

            _cancellation.ThrowIfCancellationRequested();
            for (var i = order.Count - 1; i >= 0; i--)
            {
                var node = order[i];
                node.SizeOnDisk += node.OwnFilesSize;
                node.Children.Sort(static (a, b) =>
                {
                    var bySize = b.SizeOnDisk.CompareTo(a.SizeOnDisk);
                    return bySize != 0 ? bySize : PathOrder.Compare(a.Name, b.Name);
                });
                if (node.Parent is { } parent)
                {
                    parent.SizeOnDisk += node.SizeOnDisk;
                    parent.FileCount += node.FileCount;
                }
            }
        }

        private List<ScannedFile> SelectFiles()
        {
            var files = new List<ScannedFile>();
            foreach (var group in _tracked.SelectMany(t => t).GroupBy(f => f.FileId))
            {
                if (group.Key == 0)
                {
                    files.AddRange(group);
                }
                else
                {
                    files.Add(group.Aggregate((a, b) => PathOrder.CompareFiles(a.Path, b.Path) <= 0 ? a : b));
                }
            }

            files.Sort(static (a, b) =>
            {
                var result = b.SizeOnDisk.CompareTo(a.SizeOnDisk);
                result = result != 0 ? result : b.LogicalSize.CompareTo(a.LogicalSize);
                return result != 0 ? result : PathOrder.Compare(a.Path, b.Path);
            });
            return files;
        }

        private static string Join(string folder, string name) => folder.EndsWith('\\') ? folder + name : folder + '\\' + name;
    }
}
