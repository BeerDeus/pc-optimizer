using System.Security.Cryptography;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Scanning;

/// <summary>
/// Recherche de doublons en consultation seule : taille, puis empreinte du début et de la fin, puis SHA-256 complet.
/// Seule l'empreinte complète fait foi. Un fichier modifié pendant la lecture est ignoré, jamais déclaré identique.
/// </summary>
public sealed class DuplicateFinder : IDuplicateFinder
{
    internal const int EdgeBytes = 64 * 1024;
    private const int BufferBytes = 1024 * 1024;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(100);

    private readonly ISafeFileReader _reader;
    private readonly IFileStampReader _stamps;
    private readonly Func<string, bool> _isExcluded;
    private readonly int _parallelFiles;

    /// <param name="isExcluded">Chemins à ne pas comparer, en pratique <see cref="FileAdvisor.IsExcludedFromDuplicates"/>.</param>
    /// <param name="parallelFiles">
    /// Fichiers lus en même temps, de 1 à 2. Garder 1 sur un disque dur classique : deux lectures simultanées
    /// l'obligent à des allers-retours qui ralentissent tout le PC.
    /// </param>
    public DuplicateFinder(ISafeFileReader reader, IFileStampReader stamps, Func<string, bool> isExcluded, int parallelFiles = 1)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(isExcluded);
        _reader = reader;
        _stamps = stamps;
        _isExcluded = isExcluded;
        _parallelFiles = Math.Clamp(parallelFiles, 1, 2);
    }

    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        IReadOnlyList<ScannedFile> files, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);

        // Une lecture bloquée par le disque ne retarde pas l'annulation : la tâche s'arrête d'elle-même ensuite.
        return Task.Run(() => FindCoreAsync(files, progress, cancellationToken), cancellationToken).WaitAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<DuplicateGroup>> FindCoreAsync(
        IReadOnlyList<ScannedFile> files, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var candidates = SelectCandidates(files, cancellationToken);

        // Majorant : tout lire. Il diminue dès qu'un fichier est écarté, donc la barre avance toujours.
        var meter = new Meter(progress, candidates.Sum(c => EdgeCost(c.Size) + c.Size), cancellationToken);
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = _parallelFiles,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(candidates, options, (candidate, token) =>
        {
            ReadEdges(candidate, meter, token);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var remaining = new List<Candidate>();
        foreach (var group in candidates.GroupBy(c => (c.Size, c.EdgeHash)))
        {
            var distinct = KeepDistinctFiles(group.Where(c => c.IsValid));
            if (group.Key.EdgeHash is not null && distinct.Count > 1)
            {
                remaining.AddRange(distinct);
            }
        }

        var kept = remaining.ToHashSet();
        foreach (var candidate in candidates.Where(c => c.IsValid && !kept.Contains(c)))
        {
            meter.Remove(candidate.Size);
        }

        await Parallel.ForEachAsync(remaining, options, (candidate, token) =>
        {
            ReadAll(candidate, meter, token);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        IReadOnlyList<DuplicateGroup> result =
        [
            .. remaining
                .Where(c => c.FullHash is not null)
                .GroupBy(c => (c.Size, c.FullHash))
                .Where(g => g.Skip(1).Any())
                .Select(g => new DuplicateGroup(
                    g.Key.FullHash!,
                    g.Key.Size,
                    [.. g.Select(c => c.File).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)]))
                .OrderByDescending(g => g.WastedBytes)
                .ThenBy(g => g.Files[0].Path, StringComparer.OrdinalIgnoreCase),
        ];
        cancellationToken.ThrowIfCancellationRequested();
        meter.Complete(candidates.Count(c => !c.IsValid));
        return result;
    }

    private List<Candidate> SelectCandidates(IReadOnlyList<ScannedFile> files, CancellationToken cancellationToken)
    {
        var ids = new HashSet<ulong>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<Candidate>();
        foreach (var group in files.Where(f => !f.IsCloudOnly && f.LogicalSize > 0).GroupBy(f => f.LogicalSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var distinct = group
                .Where(f => !_isExcluded(f.Path))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .Where(f => paths.Add(f.Path) && (f.FileId == 0 || ids.Add(f.FileId)))
                .Select(f => new Candidate(f))
                .ToList();
            if (distinct.Count > 1)
            {
                result.AddRange(distinct);
            }
        }

        return result;
    }

    /// <summary>L'identifiant relu sur le fichier révèle les hardlinks que l'analyse n'avait pas pu identifier.</summary>
    private static List<Candidate> KeepDistinctFiles(IEnumerable<Candidate> candidates)
    {
        var ids = new HashSet<ulong>();
        return [.. candidates.Where(c => c.Stamp.FileId == 0 || ids.Add(c.Stamp.FileId))];
    }

    private void ReadEdges(Candidate candidate, Meter meter, CancellationToken cancellationToken)
    {
        var budget = EdgeCost(candidate.Size) + candidate.Size;
        long read = 0;
        try
        {
            if (_stamps.ReadStamp(candidate.File.Path) is not { } stamp || stamp.LogicalSize != candidate.Size)
            {
                return;
            }

            candidate.Stamp = stamp;
            using var stream = _reader.OpenRead(candidate.File.Path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[EdgeBytes];
            ReadPart(stream, hash, buffer, Math.Min(candidate.Size, EdgeBytes), ref read, meter, candidate.File.Path, cancellationToken);
            var tail = EdgeCost(candidate.Size) - EdgeBytes;
            if (tail > 0)
            {
                stream.Seek(candidate.Size - tail, SeekOrigin.Begin);
                ReadPart(stream, hash, buffer, tail, ref read, meter, candidate.File.Path, cancellationToken);
            }

            if (read == EdgeCost(candidate.Size))
            {
                candidate.EdgeHash = Convert.ToHexStringLower(hash.GetHashAndReset());
                candidate.IsValid = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Fichier utilisé, disparu ou refusé : il est simplement compté parmi les fichiers ignorés.
        }
        finally
        {
            if (!candidate.IsValid)
            {
                meter.Remove(budget - read);
            }
        }
    }

    private void ReadAll(Candidate candidate, Meter meter, CancellationToken cancellationToken)
    {
        long read = 0;
        candidate.IsValid = false;
        try
        {
            using var stream = _reader.OpenRead(candidate.File.Path);
            if (stream.Length != candidate.Size)
            {
                return;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[(int)Math.Min(candidate.Size, BufferBytes)];
            ReadPart(stream, hash, buffer, candidate.Size, ref read, meter, candidate.File.Path, cancellationToken);

            // L'état d'avant la première lecture doit être intact : même taille, même date, même fichier.
            if (read == candidate.Size && _stamps.ReadStamp(candidate.File.Path) == candidate.Stamp)
            {
                candidate.FullHash = Convert.ToHexStringLower(hash.GetHashAndReset());
                candidate.IsValid = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Même traitement que pour la première passe.
        }
        finally
        {
            meter.Remove(candidate.Size - read);
        }
    }

    /// <summary>
    /// Lit <paramref name="length"/> octets, ou moins si le fichier a été raccourci. Le compte est tenu au fur et à
    /// mesure dans <paramref name="read"/> pour rester juste même si la lecture échoue en route.
    /// </summary>
    private static void ReadPart(
        Stream stream, IncrementalHash hash, byte[] buffer, long length, ref long read, Meter meter, string path,
        CancellationToken cancellationToken)
    {
        while (length > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (count == 0)
            {
                return;
            }

            hash.AppendData(buffer, 0, count);
            length -= count;
            read += count;
            meter.Add(count, path);
        }
    }

    private static long EdgeCost(long size) => Math.Min(size, 2 * EdgeBytes);

    private sealed class Candidate(ScannedFile file)
    {
        public ScannedFile File { get; } = file;

        public long Size => File.LogicalSize;

        public FileStamp Stamp { get; set; }

        public string? EdgeHash { get; set; }

        public string? FullHash { get; set; }

        public bool IsValid { get; set; }
    }

    /// <summary>Avancement en octets réellement lus sur octets restant à lire au plus.</summary>
    private sealed class Meter(IProgress<OperationProgress>? progress, long total, CancellationToken cancellation)
    {
        private readonly Lock _lock = new();
        private long _total = total;
        private long _done;
        private long _lastReport = Environment.TickCount64;

        public void Add(long bytes, string path)
        {
            lock (_lock)
            {
                _done += bytes;
                var now = Environment.TickCount64;
                if (progress is null || now - _lastReport < ReportInterval.TotalMilliseconds || cancellation.IsCancellationRequested)
                {
                    return;
                }

                _lastReport = now;
                progress.Report(new(_total > 0 ? Math.Clamp((double)_done / _total, 0, 1) : null, "Comparaison des fichiers", path));
            }
        }

        /// <summary>Retire des octets qui ne seront finalement pas lus.</summary>
        public void Remove(long bytes)
        {
            lock (_lock)
            {
                _total -= bytes;
            }
        }

        public void Complete(int ignored) => progress?.Report(new(
            1,
            "Recherche des doublons terminée",
            ignored == 0
                ? null
                : $"{Format.Count(ignored)} fichier{(ignored > 1 ? "s ignorés" : " ignoré")} : utilisé, modifié ou disparu pendant la lecture"));
    }
}
