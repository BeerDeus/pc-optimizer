using System.IO;
using System.Security.Cryptography;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>
/// Disques fictifs « C: » et « D: » dans un vrai dossier temporaire. Tout ce qui survit à une coupure est ici ;
/// les liens sont tenus à part car leur création réelle dépend du système hôte.
/// </summary>
internal sealed class PortableDisk : IDisposable
{
    // Sur la CI Windows, %TEMP% est sur le disque système, vingt fois plus lent que celui de RUNNER_TEMP pour des
    // milliers d'écritures physiques.
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } runner ? runner : Path.GetTempPath(),
        "pcopt-deplacement-" + Guid.NewGuid().ToString("N"))).FullName;

    public PortableDisk()
    {
        foreach (var drive in new[] { "C", "D" })
        {
            Directory.CreateDirectory(Path.Combine(_root, drive));
        }
    }

    public Dictionary<string, string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<KnownFolderId, string> KnownFolders { get; } = [];

    public Dictionary<char, MoveVolume> Volumes { get; } = new()
    {
        ['C'] = new() { Root = @"C:\", Serial = "C0C0-0001", FileSystem = "NTFS", FreeBytes = 50L << 30, Kind = VolumeKind.Fixed },
        ['D'] = new() { Root = @"D:\", Serial = "D0D0-0002", FileSystem = "NTFS", FreeBytes = 500L << 30, Kind = VolumeKind.Fixed },
    };

    /// <summary>Écritures annoncées faites mais encore dans le cache de chaque disque, de la plus ancienne à la plus récente.</summary>
    private readonly Dictionary<char, List<Action>> _pending = new() { ['C'] = [], ['D'] = [] };

    /// <summary>
    /// Modèle de NTFS : créer, renommer ou supprimer n'est pas sur le disque au retour, mais le devient, dans l'ordre, dès
    /// qu'un fichier du même volume est vidé. Rien ne relie l'ordre de deux volumes.
    /// </summary>
    public bool HasVolatileCache { get; init; }

    /// <summary>Faux : les originaux sont sur un autre volume que le journal, dont les écritures ne les vident pas.</summary>
    public bool JournalFlushesSource { get; init; } = true;

    public void Did(string path, Action undo)
    {
        if (HasVolatileCache)
        {
            _pending[char.ToUpperInvariant(path[0])].Add(undo);
        }
    }

    public void Flush(string path) => _pending[char.ToUpperInvariant(path[0])].Clear();

    /// <param name="kept">Pour chaque disque, part des écritures en attente qui ont eu le temps d'arriver, entre 0 et 1.</param>
    public void LosePower(Func<char, double> kept)
    {
        foreach (var (drive, pending) in _pending)
        {
            for (var i = pending.Count - 1; i >= (int)(pending.Count * kept(drive)); i--)
            {
                pending[i]();
            }

            pending.Clear();
        }
    }

    public string JournalDirectory => Path.Combine(_root, "journal");

    /// <summary>Vrai chemin sur l'hôte, noms retrouvés sans tenir compte des majuscules comme sous Windows.</summary>
    public string Host(string path)
    {
        Assert.True(WindowsPath.TryNormalize(path, out var normalized), path);
        var current = Path.Combine(_root, normalized[..1]);
        foreach (var segment in WindowsPath.Segments(normalized))
        {
            var next = Path.Combine(current, segment);
            if (!Path.Exists(next) && Directory.Exists(current))
            {
                next = Directory.EnumerateFileSystemEntries(current)
                    .FirstOrDefault(e => string.Equals(Path.GetFileName(e), segment, StringComparison.OrdinalIgnoreCase)) ?? next;
            }

            current = next;
        }

        return current;
    }

    /// <summary>Suit les liens placés sur les dossiers parents, et sur l'élément lui-même si demandé.</summary>
    public string Follow(string path, bool includeSelf)
    {
        for (var hops = 0; hops < 10; hops++)
        {
            var link = Links.Keys.FirstOrDefault(k => WindowsPath.IsStrictlyUnder(path, k) || (includeSelf && WindowsPath.AreEqual(path, k)));
            if (link is null)
            {
                return path;
            }

            path = Links[link] + path[link.Length..];
        }

        throw new InvalidOperationException("Boucle de liens.");
    }

    public string AddFile(string path, string content, DateTime? date = null)
    {
        var host = Host(path);
        Directory.CreateDirectory(Path.GetDirectoryName(host)!);
        File.WriteAllText(host, content);
        File.SetLastWriteTimeUtc(host, date ?? new DateTime(2024, 5, 17, 8, 30, 0, DateTimeKind.Utc));
        return path;
    }

    public void AddFolder(string path) => Directory.CreateDirectory(Host(path));

    public void AddLink(string path, string target)
    {
        AddFolder(path);
        Links[path] = target;
    }

    public bool Exists(string path) => Path.Exists(Host(path));

    public string ReadText(string path) => File.ReadAllText(Host(path));

    /// <summary>Tous les fichiers des deux disques, sous leur nom Windows.</summary>
    public Dictionary<string, string> AllFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var drive in new[] { 'C', 'D' })
        {
            var top = Path.Combine(_root, drive.ToString());
            foreach (var file in Directory.EnumerateFiles(top, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                files[$@"{drive}:\{Path.GetRelativePath(top, file).Replace(Path.DirectorySeparatorChar, '\\')}"] = File.ReadAllText(file);
            }
        }

        return files;
    }

    public IEnumerable<string> AllFolders()
    {
        foreach (var drive in new[] { 'C', 'D' })
        {
            var top = Path.Combine(_root, drive.ToString());
            foreach (var folder in Directory.EnumerateDirectories(top, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                yield return $@"{drive}:\{Path.GetRelativePath(top, folder).Replace(Path.DirectorySeparatorChar, '\\')}";
            }
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

/// <summary>Implémentation de test par System.IO. Chaque écriture passe par l'injecteur de pannes.</summary>
internal sealed class PortableMoveFileSystem(PortableDisk disk, FaultInjector faults) : IMoveFileSystem
{
    /// <summary>Fichiers « ouverts par un programme ».</summary>
    public HashSet<string> Locked { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Denied { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, MoveEntry> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, MoveAccess> Accesses { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Comme NTFS pour un fichier à plusieurs liens physiques : la liste du dossier n'est pas à jour.</summary>
    public HashSet<string> StaleListing { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tous les chemins désignent le même fichier physique.</summary>
    public bool SameIdentity { get; set; }

    /// <summary>Pilote qui refuse la lecture directe du disque.</summary>
    public bool OnlyCache { get; set; }

    /// <summary>Appelé après chaque lecture complète d'un fichier, avec son chemin.</summary>
    public Action<string>? AfterFingerprint { get; set; }

    /// <summary>Corruption silencieuse : modifie un octet de la copie qui vient d'être écrite.</summary>
    public Func<string, bool>? CorruptCopy { get; set; }

    public MoveEntry? Find(string path)
    {
        faults.Read();
        if (!disk.Volumes.ContainsKey(char.ToUpperInvariant(path[0])))
        {
            // Comme Windows : sur une lettre sans disque, tout est simplement « introuvable ».
            return null;
        }

        path = disk.Follow(path, includeSelf: false);
        var host = disk.Host(path);
        return Path.Exists(host) ? Entry(path, host) : null;
    }

    public IReadOnlyList<MoveEntry> List(string directory)
    {
        faults.Read();
        RequireVolume(directory);
        directory = disk.Follow(directory, includeSelf: true);
        if (Denied.Contains(directory))
        {
            throw new MoveIOException(MoveErrorKind.AccessDenied, directory, "Accès refusé.");
        }

        var host = disk.Host(directory);
        if (!Directory.Exists(host))
        {
            throw new MoveIOException(MoveErrorKind.NotFound, directory, "Dossier absent.");
        }

        return
        [
            .. Directory.EnumerateFileSystemEntries(host).Order(StringComparer.Ordinal)
                .Select(e => (Path: directory.TrimEnd('\\') + '\\' + Path.GetFileName(e), Host: e))
                .Select(e => StaleListing.Contains(e.Path) ? Entry(e.Path, e.Host) with { Size = 1 } : Entry(e.Path, e.Host)),
        ];
    }

    public MoveVolume? GetVolume(string path)
    {
        faults.Read();
        return disk.Volumes.GetValueOrDefault(char.ToUpperInvariant(path[0]));
    }

    public MoveAccess Probe(string path)
    {
        faults.Read();
        if (Accesses.TryGetValue(path, out var access))
        {
            return access;
        }

        return new()
        {
            Problem = Locked.Contains(path) ? MoveErrorKind.InUse : Denied.Contains(path) ? MoveErrorKind.AccessDenied : null,
            AllocatedSize = Find(path)?.Size,
        };
    }

    public bool CanCreateIn(string directory) => !Denied.Contains(directory);

    public IPinnedItem Open(string path, PinMode mode)
    {
        var entry = Find(path) ?? throw new MoveIOException(MoveErrorKind.NotFound, path, "Élément absent.");
        if (Locked.Contains(path))
        {
            throw new MoveIOException(MoveErrorKind.InUse, path, "Le fichier est utilisé.");
        }

        if (Denied.Contains(path))
        {
            throw new MoveIOException(MoveErrorKind.AccessDenied, path, "Accès refusé.");
        }

        return new Pinned(this, disk, faults, disk.Follow(path, includeSelf: false), entry, mode);
    }

    public void CreateDirectory(string path) => faults.Write("dossier " + path, () =>
    {
        RequireFree(path);
        Directory.CreateDirectory(disk.Host(path));
        disk.Did(path, () => Directory.Delete(disk.Host(path)));
    });

    public void WriteNewFile(string path, ReadOnlySpan<byte> content)
    {
        var bytes = content.ToArray();
        faults.Write(
            "écriture " + path,
            () =>
            {
                RequireFree(path);
                File.WriteAllBytes(disk.Host(path), bytes);
                disk.Flush(path);
            },
            () => WriteTorn(path, bytes));
    }

    public void CopyFile(IPinnedItem source, string destination, Action<long>? bytesCopied, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var stream = new FileStream(disk.Host(source.FinalPath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }

        faults.Write(
            "copie " + destination,
            () =>
            {
                RequireFree(destination);
                if (CorruptCopy?.Invoke(destination) == true && bytes.Length > 0)
                {
                    bytes[^1] ^= 1;
                }

                File.WriteAllBytes(disk.Host(destination), bytes);
                File.SetLastWriteTimeUtc(disk.Host(destination), source.Entry.LastWriteUtc);
                disk.Flush(destination);
                bytesCopied?.Invoke(bytes.Length);
            },
            () => WriteTorn(destination, bytes));
    }

    public void CopyDirectoryMetadata(string source, string destination) => faults.Write(
        "dates du dossier " + destination,
        () =>
        {
            var before = Directory.GetLastWriteTimeUtc(disk.Host(destination));
            Directory.SetLastWriteTimeUtc(disk.Host(destination), Directory.GetLastWriteTimeUtc(disk.Host(source)));
            disk.Did(destination, () => Directory.SetLastWriteTimeUtc(disk.Host(destination), before));
        });

    public void Rename(string source, string destination) => faults.Write($"renommage {source} -> {destination}", () =>
    {
        RequireFree(destination);
        Assert.Equal(char.ToUpperInvariant(source[0]), char.ToUpperInvariant(destination[0]));
        Move(source, destination);
        disk.Did(destination, () => Move(destination, source));
    });

    public void SetJunction(string emptyDirectory, string target) => faults.Write("lien " + emptyDirectory, () =>
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(disk.Host(emptyDirectory)));
        disk.Links[emptyDirectory] = target;
        disk.Did(emptyDirectory, () => disk.Links.Remove(emptyDirectory));
    });

    private void Move(string source, string destination)
    {
        var from = disk.Host(source);
        var to = disk.Host(destination);
        if (!Directory.Exists(from))
        {
            File.Move(from, to, overwrite: false);
            return;
        }

        Directory.Move(from, to);
        foreach (var link in disk.Links.Keys.Where(k => WindowsPath.IsSameOrUnder(k, source)).ToList())
        {
            disk.Links.Remove(link, out var target);
            disk.Links[destination + link[source.Length..]] = target!;
        }
    }

    /// <summary>
    /// Coupure pendant une écriture. Avec un cache, le pire cas de NTFS : la taille est déjà la bonne, le contenu n'est que
    /// des zéros. Sinon, la première moitié du fichier.
    /// </summary>
    private void WriteTorn(string path, byte[] bytes)
    {
        File.WriteAllBytes(disk.Host(path), disk.HasVolatileCache ? new byte[bytes.Length] : bytes[..(bytes.Length / 2)]);
        disk.Did(path, () => File.Delete(disk.Host(path)));
    }

    private static void RequireVolume(PortableDisk disk, string path)
    {
        if (!disk.Volumes.ContainsKey(char.ToUpperInvariant(path[0])))
        {
            throw new MoveIOException(MoveErrorKind.NotFound, path, "Disque absent.");
        }
    }

    private void RequireVolume(string path) => RequireVolume(disk, path);

    private void RequireFree(string path)
    {
        RequireVolume(path);
        if (disk.Exists(path))
        {
            throw new MoveIOException(MoveErrorKind.NameTaken, path, "Ce nom est déjà pris.");
        }
    }

    private MoveEntry Entry(string path, string host)
    {
        var isDirectory = Directory.Exists(host);
        var entry = new MoveEntry
        {
            Name = Path.GetFileName(host),
            IsDirectory = isDirectory,
            Size = isDirectory ? 0 : new FileInfo(host).Length,
            LastWriteUtc = File.GetLastWriteTimeUtc(host),
            IsLink = disk.Links.ContainsKey(path),
            LinkTarget = disk.Links.GetValueOrDefault(path),
        };
        return Overrides.TryGetValue(path, out var special)
            ? entry with { IsCloud = special.IsCloud, IsEncrypted = special.IsEncrypted, IsSpecial = special.IsSpecial }
            : entry;
    }

    private sealed class Pinned : IPinnedItem
    {
        private readonly PortableMoveFileSystem _owner;
        private readonly PortableDisk _disk;
        private readonly FaultInjector _faults;
        private readonly string _host;
        private readonly PinMode _mode;
        private readonly FileStream? _stream;

        public Pinned(PortableMoveFileSystem owner, PortableDisk disk, FaultInjector faults, string path, MoveEntry entry, PinMode mode)
        {
            _owner = owner;
            _disk = disk;
            _faults = faults;
            _host = disk.Host(path);
            _mode = mode;
            Entry = entry;
            FinalPath = path;
            // Deux casses d'un même chemin désignent le même fichier sous Windows.
            var identity = OperatingSystem.IsWindows() ? _host.ToUpperInvariant() : _host;
            Identity = owner.SameIdentity ? "même fichier" : identity;
            if (!entry.IsDirectory)
            {
                // Aucun verrou, sur tous les systèmes : le moteur doit rester sûr même si le fichier tenu est modifié. Le
                // vrai verrouillage de Windows est vérifié par WindowsMoveFileSystemTests.
                _stream = new FileStream(_host, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
        }

        public MoveEntry Entry { get; }

        public string FinalPath { get; }

        public string Identity { get; }

        public bool IsReadFromDisk => _mode == PinMode.ReadFromDisk && !_owner.OnlyCache;

        public FileFingerprint ComputeFingerprint(Action<long>? bytesRead, CancellationToken cancellationToken)
        {
            _faults.Read();
            cancellationToken.ThrowIfCancellationRequested();
            RequireVolume(_disk, FinalPath);
            _stream!.Position = 0;
            var hash = SHA256.HashData(_stream);
            var length = _stream.Position;
            bytesRead?.Invoke(length);
            _owner.AfterFingerprint?.Invoke(FinalPath);
            return new(length, Convert.ToHexStringLower(hash));
        }

        public void Delete()
        {
            Assert.Equal(PinMode.Delete, _mode);
            _faults.Write("suppression " + FinalPath, () =>
            {
                RequireVolume(_disk, FinalPath);
                var date = File.GetLastWriteTimeUtc(_host);
                if (!Entry.IsDirectory)
                {
                    var content = File.ReadAllBytes(_host);
                    File.Delete(_host);
                    _disk.Did(FinalPath, () =>
                    {
                        File.WriteAllBytes(_disk.Host(FinalPath), content);
                        File.SetLastWriteTimeUtc(_disk.Host(FinalPath), date);
                    });
                }
                else if (_disk.Links.Remove(FinalPath, out var target))
                {
                    Directory.Delete(_host, recursive: false);
                    _disk.Did(FinalPath, () =>
                    {
                        Directory.CreateDirectory(_disk.Host(FinalPath));
                        _disk.Links[FinalPath] = target;
                    });
                }
                else if (Directory.EnumerateFileSystemEntries(_host).Any())
                {
                    throw new MoveIOException(MoveErrorKind.NotEmpty, FinalPath, "Le dossier n'est pas vide.");
                }
                else
                {
                    Directory.Delete(_host, recursive: false);
                    _disk.Did(FinalPath, () =>
                    {
                        Directory.CreateDirectory(_disk.Host(FinalPath));
                        Directory.SetLastWriteTimeUtc(_disk.Host(FinalPath), date);
                    });
                }
            });
        }

        public void Dispose() => _stream?.Dispose();
    }
}

/// <summary>Vrais fichiers journaux, avec coupure avant, au milieu ou après chaque ligne.</summary>
internal sealed class FaultyJournalStorage(IMoveJournalStorage inner, FaultInjector faults, Action? flushed = null) : IMoveJournalStorage
{
    public IReadOnlyList<Guid> List()
    {
        faults.Read();
        return inner.List();
    }

    public byte[] Read(Guid job)
    {
        faults.Read();
        return inner.Read(job);
    }

    public bool IsInUse(Guid job)
    {
        faults.Read();
        return inner.IsInUse(job);
    }

    public IMoveJournalFile Create(Guid job, long reservedBytes)
    {
        IMoveJournalFile? file = null;
        try
        {
            faults.Write("création du journal", () => file = inner.Create(job, reservedBytes));
            return new Journal(file!, faults, flushed);
        }
        catch
        {
            // Coupé juste après la création : à la mort d'un vrai processus, Windows ferme ses fichiers. L'appelant ne peut
            // pas le faire, il n'a jamais reçu celui-ci.
            file?.Dispose();
            throw;
        }
    }

    public IMoveJournalFile Open(Guid job)
    {
        faults.Read();
        return new Journal(inner.Open(job), faults, flushed);
    }

    public string? Archive(Guid job, Func<byte[], bool> isStillUnusable)
    {
        string? archive = null;
        faults.Write("archivage du journal", () => archive = inner.Archive(job, isStillUnusable));
        return archive;
    }

    public IDisposable LockAdmission()
    {
        faults.Read();
        return inner.LockAdmission();
    }

    private sealed class Journal(IMoveJournalFile file, FaultInjector faults, Action? flushed) : IMoveJournalFile
    {
        public byte[] ReadAll()
        {
            faults.Read();
            return file.ReadAll();
        }

        public void Truncate(long length) => faults.Write("journal : fin retirée", () => file.Truncate(length));

        public void Append(ReadOnlySpan<byte> line)
        {
            var bytes = line.ToArray();
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            var name = text[(text.IndexOf(':', StringComparison.Ordinal) + 2)..text.IndexOf(',', StringComparison.Ordinal)].Trim('"');
            faults.Write(
                "journal " + name,
                () =>
                {
                    file.Append(bytes);
                    flushed?.Invoke();
                },
                () => file.Append(bytes.AsSpan(0, bytes.Length / 2)));
        }

        public void ReleaseReserve() => file.ReleaseReserve();

        public void Dispose() => file.Dispose();
    }
}

/// <summary>
/// Journaux en mémoire, qui survivent à une coupure comme un disque. Sert aux milliers de doubles coupures, où forcer
/// l'écriture physique de chaque ligne prendrait des heures sous Windows ; les autres tests utilisent les vrais fichiers.
/// </summary>
internal sealed class MemoryJournalStorage : IMoveJournalStorage
{
    private readonly Dictionary<Guid, List<byte>> _journals = [];
    private readonly HashSet<Guid> _open = [];

    public IReadOnlyList<Guid> List() => [.. _journals.Keys];

    public byte[] Read(Guid job) => [.. _journals[job]];

    public bool IsInUse(Guid job) => _open.Contains(job);

    public IMoveJournalFile Create(Guid job, long reservedBytes)
    {
        _journals.Add(job, []);
        return Open(job);
    }

    public IMoveJournalFile Open(Guid job) => _open.Add(job) ? new Journal(this, job) : throw new MoveJobBusyException();

    public string? Archive(Guid job, Func<byte[], bool> isStillUnusable) => throw new NotSupportedException();

    public IDisposable LockAdmission() => new MemoryStream();

    private sealed class Journal(MemoryJournalStorage storage, Guid job) : IMoveJournalFile
    {
        private readonly List<byte> _bytes = storage._journals[job];

        public byte[] ReadAll() => [.. _bytes];

        public void Truncate(long length) => _bytes.RemoveRange((int)length, _bytes.Count - (int)length);

        public void Append(ReadOnlySpan<byte> line) => _bytes.AddRange(line);

        public void ReleaseReserve()
        {
        }

        public void Dispose() => storage._open.Remove(job);
    }
}
