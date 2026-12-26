using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Core.Safety;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>Un « démarrage » de l'application : services neufs sur les disques laissés par le précédent.</summary>
internal sealed class MoveSession
{
    public MoveSession(MoveBench bench, FaultInjector? faults = null)
    {
        Faults = faults ?? new FaultInjector();
        Files = new PortableMoveFileSystem(bench.Disk, Faults);
        var resolver = new DiskResolver(bench.Disk);
        KnownFolders = new FakeKnownFolders(bench.Disk, Faults);
        Service = new MoveService(new MoveDependencies
        {
            Guard = new PathGuard(new FakeLocations(), resolver),
            Resolver = resolver,
            Files = Files,
            Journals = new FaultyJournalStorage(
                bench.Journals ?? new FileMoveJournalStorage(bench.Disk.JournalDirectory) { BeforeWrite = bench.JournalDisk },
                Faults,
                () =>
                {
                    if (bench.Disk.JournalFlushesSource)
                    {
                        bench.Disk.Flush(@"C:\");
                    }
                }),
            KnownFolders = KnownFolders,
            OneDrive = bench.OneDrive,
            Games = bench.Games,
            Storage = bench.Storage,
            FileUsers = bench.Users,
            History = bench.History,
        });
    }

    public FaultInjector Faults { get; }

    public PortableMoveFileSystem Files { get; }

    public FakeKnownFolders KnownFolders { get; }

    public MoveService Service { get; }

    public async Task<ExecutionReport> MoveAsync(MoveRequest request, CancellationToken cancellationToken = default)
    {
        var simulation = await Service.SimulateAsync(request, null, CancellationToken.None);
        Assert.Empty(simulation.Recap.Blockers);
        return await Service.ExecuteAsync(simulation.Confirm(), null, cancellationToken);
    }

    public async Task<MoveJob> OnlyJobAsync() => Assert.Single(await Service.ListOpenJobsAsync(default));

    public Task<ExecutionReport> ResumeAsync(Guid job, CancellationToken cancellationToken = default) =>
        Service.ResumeAsync(job, null, cancellationToken);

    public async Task<ExecutionReport> FinalizeAsync(Guid job, CancellationToken cancellationToken = default) =>
        await Service.FinalizeAsync((await Service.SimulateFinalizeAsync(job, default)).Confirm(), null, cancellationToken);

    public async Task<ExecutionReport> RollbackAsync(Guid job, CancellationToken cancellationToken = default) =>
        await Service.RollbackAsync((await Service.SimulateRollbackAsync(job, default)).Confirm(), null, cancellationToken);
}

/// <summary>Tout ce qui survit d'un démarrage à l'autre, et le vérificateur d'invariant, indépendant du moteur.</summary>
internal sealed class MoveBench : IDisposable
{
    public const string Documents = @"C:\Users\Zoé\Documents";
    public const string Project = @"C:\Données\Projets été";
    public const string Target = @"D:\Perso";

    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _strangers = new(StringComparer.Ordinal);

    public PortableDisk Disk { get; private init; } = new();

    public FakeOneDrive OneDrive { get; } = new();

    public FakeGames Games { get; } = new();

    public FakeStorage Storage { get; } = new();

    public FakeUsers Users { get; } = new();

    public FakeHistory History { get; } = new();

    /// <summary>Appelé avant chaque écriture physique d'une ligne de journal, pour simuler un disque système plein.</summary>
    public Action? JournalDisk { get; set; }

    /// <summary><c>null</c> = vrais fichiers journaux.</summary>
    public IMoveJournalStorage? Journals { get; private init; }

    public MoveRequest Request { get; private set; } = null!;

    public string Source => Request.SourcePath;

    /// <summary>Destination attendue ; « (2) » si le nom était pris dès le départ.</summary>
    public string Destination { get; set; } = null!;

    public IReadOnlyDictionary<string, string> Originals => _originals;

    public static MoveBench Create(string scenario, bool small = false, PortableDisk? disk = null)
    {
        var bench = new MoveBench { Journals = small ? new MemoryJournalStorage() : null, Disk = disk ?? new() };
        foreach (var (id, name) in FakeKnownFolders.Names)
        {
            bench.Disk.KnownFolders[id] = @"C:\Users\Zoé\" + name;
            bench.Disk.AddFolder(bench.Disk.KnownFolders[id]);
        }

        bench.Disk.AddFolder(Target);
        bench.Stranger(@"C:\Données\voisin.txt", "voisin sur C");
        bench.Stranger(@"D:\Perso\voisin.txt", "voisin sur D");
        switch (scenario)
        {
            case "dossier connu":
                bench.Request = new()
                {
                    Kind = MoveKind.KnownFolder,
                    KnownFolder = KnownFolderId.Documents,
                    SourcePath = Documents,
                    DestinationDirectory = Target,
                };
                break;
            case "dossier" or "dossier avec lien":
                bench.Request = new()
                {
                    Kind = MoveKind.UserItem,
                    SourcePath = Project,
                    DestinationDirectory = Target,
                    LeaveLink = scenario.EndsWith("lien", StringComparison.Ordinal),
                };
                break;
            case "fichier":
                bench.Request = new() { Kind = MoveKind.UserItem, SourcePath = @"C:\Données\Vidéo d'été.mp4", DestinationDirectory = Target };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        bench.Destination = Target + bench.Source[bench.Source.LastIndexOf('\\')..];
        if (scenario == "fichier")
        {
            bench.Original(string.Empty, "contenu de la vidéo");
            return bench;
        }

        bench.Original("lettre été.txt", "Chère Zoé");
        bench.Original(@"Sous\rapport.txt", "chiffres");
        if (!small)
        {
            bench.Original("vide.txt", string.Empty);
            bench.Original(@"Sous\Profond\NOTE.TXT", "majuscules");
            bench.Disk.AddFolder(bench.Source + @"\Dossier vide");
        }

        return bench;
    }

    public MoveSession Start(FaultInjector? faults = null) => new(this, faults);

    public string Original(string relative, string content)
    {
        var path = relative.Length == 0 ? Source : Source + '\\' + relative;
        _originals[relative] = content;
        return Disk.AddFile(path, content);
    }

    public string Stranger(string path, string content)
    {
        _strangers[path] = content;
        return Disk.AddFile(path, content);
    }

    /// <summary>
    /// Chaque contenu d'origine existe à au moins un endroit prévu par le journal, rien d'étranger n'a changé.
    /// </summary>
    public void AssertNothingLost()
    {
        var files = Disk.AllFiles();
        var roots = PossibleRoots();
        foreach (var (relative, content) in _originals)
        {
            Assert.True(
                roots.Any(r => files.TryGetValue(relative.Length == 0 ? r : r + '\\' + relative, out var found) && found == content),
                $"PERDU : « {relative} ». Fichiers : {string.Join(" | ", files.Keys)}");
        }

        foreach (var (path, content) in _strangers)
        {
            Assert.True(files.TryGetValue(path, out var found) && found == content, "Fichier étranger touché : " + path);
        }
    }

    public void AssertOriginalsAt(string root)
    {
        var files = Disk.AllFiles();
        foreach (var (relative, content) in _originals)
        {
            var path = relative.Length == 0 ? root : root + '\\' + relative;
            Assert.True(files.ContainsKey(path), $"Absent : {path}. Fichiers : {string.Join(" | ", files.Keys)}");
            Assert.Equal(content, files[path]);
        }
    }

    public string Aside(MoveJob job) => MoveNames.OriginalAside(job.Plan.SourcePath, job.Id);

    /// <summary>État final après confirmation : tout est à destination, plus aucune trace ailleurs.</summary>
    public void AssertCompleted()
    {
        AssertNothingLost();
        AssertOriginalsAt(Destination);
        AssertNoTemporary();
        if (Request.LeaveLink)
        {
            Assert.Equal(Destination, Disk.Links[Source]);
        }
        else
        {
            Assert.False(Disk.Exists(Source), "L'original devrait avoir disparu.");
        }

        if (Request.KnownFolder is { } id)
        {
            Assert.Equal(Destination, Disk.KnownFolders[id]);
        }
    }

    /// <summary>État final après retour : tout est comme avant.</summary>
    public void AssertRolledBack()
    {
        AssertNothingLost();
        AssertOriginalsAt(Source);
        AssertNoTemporary();
        Assert.Empty(Disk.Links);
        Assert.False(Disk.Exists(Destination), "La copie devrait avoir disparu.");
        if (Request.KnownFolder is { } id)
        {
            Assert.Equal(Source, Disk.KnownFolders[id]);
        }
    }

    public void AssertAwaiting(MoveJob job)
    {
        Assert.Equal(MoveStage.AwaitingConfirmation, job.Stage);
        AssertNothingLost();
        AssertOriginalsAt(Destination);
        AssertOriginalsAt(Request.LeaveLink ? Aside(job) : Source);
    }

    public void AssertNoTemporary() =>
        Assert.DoesNotContain(Disk.AllFolders().Concat(Disk.AllFiles().Keys), f => f.Contains(".pcopt-", StringComparison.Ordinal));

    public void Dispose() => Disk.Dispose();

    private List<string> PossibleRoots()
    {
        var parentOfSource = Source[..Source.LastIndexOf('\\')];
        var entries = Disk.AllFolders().Concat(Disk.AllFiles().Keys).ToList();
        return
        [
            Source,
            Destination,
            .. entries.Where(e => e.StartsWith(Source + ".pcopt-original-", StringComparison.Ordinal) && e.LastIndexOf('\\') == parentOfSource.Length),
            .. entries.Where(e => e.StartsWith(Target + '\\', StringComparison.Ordinal) && e.EndsWith(@".partiel\contenu", StringComparison.Ordinal)),
        ];
    }
}

internal sealed class DiskResolver(PortableDisk disk) : IPathResolver
{
    public string? Resolve(string path) => WindowsPath.TryNormalize(path, out var normalized) ? disk.Follow(normalized, includeSelf: true) : null;
}

/// <summary>Registre fictif : aucun vrai dossier Windows n'est lu ni changé.</summary>
internal sealed class FakeKnownFolders(PortableDisk disk, FaultInjector faults) : IKnownFolderService
{
    public static IReadOnlyDictionary<KnownFolderId, string> Names { get; } = new Dictionary<KnownFolderId, string>
    {
        [KnownFolderId.Desktop] = "Desktop",
        [KnownFolderId.Documents] = "Documents",
        [KnownFolderId.Downloads] = "Downloads",
        [KnownFolderId.Music] = "Music",
        [KnownFolderId.Pictures] = "Pictures",
        [KnownFolderId.Videos] = "Videos",
    };

    public bool Refuse { get; set; }

    public IReadOnlyList<KnownFolder> List() =>
        [.. disk.KnownFolders.Select(f => new KnownFolder { Id = f.Key, DisplayName = Names[f.Key], CurrentPath = f.Value, IsOnSystemDrive = true })];

    public string GetPath(KnownFolderId id)
    {
        faults.Read();
        return disk.KnownFolders[id];
    }

    public void SetPath(KnownFolderId id, string path) => faults.Write("dossier Windows -> " + path, () =>
    {
        if (Refuse)
        {
            throw new UnauthorizedAccessException("Refusé par une stratégie.");
        }

        disk.KnownFolders[id] = path;
    });
}

internal sealed class FakeOneDrive : IOneDriveDetector
{
    public string? Root { get; set; }

    public string? FindOneDriveRoot(string path) => Root is not null && WindowsPath.IsSameOrUnder(path, Root) ? Root : null;
}

internal sealed class FakeGames : IGameDetector
{
    public List<InstalledGame> Games { get; } = [];

    public Task<IReadOnlyList<InstalledGame>> DetectAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<InstalledGame>>(Games);
}

internal sealed class FakeUsers : IFileUserInspector
{
    public List<string> Programs { get; } = [];

    public IReadOnlyList<string> FindPrograms(IReadOnlyList<string> paths) => Programs;
}

internal sealed class FakeStorage : IStorageInventory
{
    public PhysicalDisk SourceDisk { get; set; } = Disk(0);

    public PhysicalDisk TargetDisk { get; set; } = Disk(1);

    public VolumeInfo SourceVolume { get; set; } = Volume(@"C:\", 0) with { IsSystem = true };

    public VolumeInfo TargetVolume { get; set; } = Volume(@"D:\", 1);

    public Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new StorageSnapshot([SourceDisk, TargetDisk], [SourceVolume, TargetVolume]));

    private static PhysicalDisk Disk(int number) => new()
    {
        Number = number,
        Media = MediaKind.Ssd,
        Bus = BusKind.Nvme,
        IsRemovable = false,
        Health = new() { State = HealthState.Healthy },
    };

    private static VolumeInfo Volume(string root, int disk) => new()
    {
        Root = root,
        FileSystem = "NTFS",
        Kind = VolumeKind.Fixed,
        DiskNumbers = [disk],
    };
}

internal sealed class FakeHistory : IHistoryStore
{
    public List<HistoryEntry> Entries { get; } = [];

    public bool Broken { get; set; }

    public void Append(HistoryEntry entry)
    {
        if (Broken)
        {
            throw new IOException("Disque plein.");
        }

        Entries.Insert(0, entry);
    }

    public void MarkUndone(Guid id, DateTimeOffset date)
    {
        var index = Entries.FindIndex(e => e.Id == id);
        Entries[index] = Entries[index] with { UndoneAt = date };
    }

    public IReadOnlyList<HistoryEntry> Load() => [.. Entries];
}
