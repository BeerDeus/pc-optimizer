using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Core.Moving;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Moving;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Moving;

/// <summary>
/// Déplacements complets par le vrai système de fichiers, dans un dossier temporaire. Source et cible sont sur le même
/// disque (règle assouplie pour le test) et les dossiers Windows sont fictifs : SHSetKnownFolderPath n'est jamais appelé.
/// </summary>
public class WindowsMoveServiceTests
{
    public static TheoryData<bool, bool> FolderCases => new() { { false, false }, { false, true }, { true, false } };

    [SkippableTheory]
    [MemberData(nameof(FolderCases))]
    public async Task Deplacement_complet_puis_confirmation(bool knownFolder, bool leaveLink)
    {
        using var temp = new TempFolder();
        temp.RequireOutsideUserProfiles();
        var bench = new Bench(temp, knownFolder, leaveLink);
        var before = bench.Snapshot(bench.Source);
        var service = bench.Start();
        var job = await bench.MoveAsync(service);
        Assert.Equal(before, bench.Snapshot(bench.Destination));
        Assert.Equal(before, bench.Snapshot(leaveLink ? MoveNames.OriginalAside(bench.Source, job.Id) : bench.Source));
        if (leaveLink)
        {
            Assert.Equal(before, bench.Snapshot(bench.Source));
        }

        var simulation = await service.SimulateFinalizeAsync(job.Id, default);
        Assert.Empty(simulation.Recap.Blockers);
        var report = await service.FinalizeAsync(simulation.Confirm(), null, default);
        Assert.True(report.Outcome == ActionOutcome.Succeeded, report.Summary + string.Join(" | ", report.Issues));
        Assert.Equal(before, bench.Snapshot(bench.Destination));
        Assert.False(Directory.Exists(MoveNames.OriginalAside(bench.Source, job.Id)));
        Assert.Equal(leaveLink, Directory.Exists(bench.Source));
        if (leaveLink)
        {
            Assert.Equal(before, bench.Snapshot(bench.Source));
        }

        if (knownFolder)
        {
            Assert.Equal(bench.Destination, bench.KnownFolders.Path, ignoreCase: true);
        }

        bench.AssertNoTemporary();
    }

    [SkippableTheory]
    [MemberData(nameof(FolderCases))]
    public async Task Deplacement_complet_puis_retour(bool knownFolder, bool leaveLink)
    {
        using var temp = new TempFolder();
        temp.RequireOutsideUserProfiles();
        var bench = new Bench(temp, knownFolder, leaveLink);
        var before = bench.Snapshot(bench.Source);
        var service = bench.Start();
        var job = await bench.MoveAsync(service);
        var simulation = await service.SimulateRollbackAsync(job.Id, default);
        var report = await service.RollbackAsync(simulation.Confirm(), null, default);
        Assert.True(report.Outcome == ActionOutcome.Succeeded, report.Summary + string.Join(" | ", report.Issues));
        Assert.Equal(before, bench.Snapshot(bench.Source));
        Assert.False(File.GetAttributes(bench.Source).HasFlag(FileAttributes.ReparsePoint));
        Assert.False(Directory.Exists(bench.Destination));
        Assert.Equal(bench.Source, bench.KnownFolders.Path, ignoreCase: true);
        bench.AssertNoTemporary();
    }

    [SkippableFact]
    public async Task Fichier_seul()
    {
        using var temp = new TempFolder();
        temp.RequireOutsideUserProfiles();
        var bench = new Bench(temp, knownFolder: false, leaveLink: false);
        var file = Path.Combine(bench.Source, "Sous", "rapport été.txt");
        var service = bench.Start();
        var request = new MoveRequest { Kind = MoveKind.UserItem, SourcePath = file, DestinationDirectory = bench.Target };
        var job = await bench.MoveAsync(service, request);
        await service.FinalizeAsync((await service.SimulateFinalizeAsync(job.Id, default)).Confirm(), null, default);
        Assert.False(File.Exists(file));
        Assert.Equal("chiffres", File.ReadAllText(Path.Combine(bench.Target, "rapport été.txt")));
    }

    [SkippableFact]
    public async Task Junction_dans_la_source_laissee_sur_place()
    {
        using var temp = new TempFolder();
        temp.RequireOutsideUserProfiles();
        var bench = new Bench(temp, knownFolder: false, leaveLink: false);
        var outside = temp.File("ailleurs\\précieux.txt", "précieux");
        temp.Junction("source\\Projets\\Raccourci", temp.Combine("ailleurs"));
        var service = bench.Start();
        var job = await bench.MoveAsync(service);
        Assert.False(Directory.Exists(Path.Combine(bench.Destination, "Raccourci")));
        var report = await service.FinalizeAsync((await service.SimulateFinalizeAsync(job.Id, default)).Confirm(), null, default);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item.EndsWith("Raccourci", StringComparison.Ordinal));
        Assert.Equal("précieux", File.ReadAllText(outside));
        Assert.True(Directory.Exists(Path.Combine(bench.Source, "Raccourci")));
        Assert.False(File.Exists(Path.Combine(bench.Source, "Sous", "rapport été.txt")));
    }

    [SkippableFact]
    public async Task Fichier_ouvert_par_un_programme_bloque_la_simulation()
    {
        using var temp = new TempFolder();
        temp.RequireOutsideUserProfiles();
        var bench = new Bench(temp, knownFolder: false, leaveLink: false);
        using var user = new FileStream(
            Path.Combine(bench.Source, "Sous", "rapport été.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var simulation = await bench.Start().SimulateAsync(bench.Request, null, default);
        Assert.Contains(simulation.Recap.Blockers, b => b.Contains("rapport été.txt", StringComparison.Ordinal) && b.StartsWith("Fermez", StringComparison.Ordinal));
    }

    [SkippableTheory]
    [MemberData(nameof(FolderCases))]
    public async Task Coupure_a_chaque_ecriture_sur_le_vrai_disque(bool knownFolder, bool leaveLink)
    {
        for (var crash = 1; ; crash++)
        {
            foreach (var kind in new[] { CrashKind.Before, CrashKind.After })
            {
                using var temp = new TempFolder();
                temp.RequireOutsideUserProfiles();
                var bench = new Bench(temp, knownFolder, leaveLink);
                var before = bench.Snapshot(bench.Source);
                try
                {
                    var service = bench.Start(new FaultInjector { CrashAt = crash, Kind = kind });
                    var started = await bench.MoveAsync(service);
                    await service.FinalizeAsync((await service.SimulateFinalizeAsync(started.Id, default)).Confirm(), null, default);

                    // Plus aucune écriture à couper : tous les cas ont été vus.
                    Assert.True(crash > 20);
                    return;
                }
                catch (CrashException)
                {
                    // Attendu : on redémarre avec des services neufs.
                }

                var next = bench.Start();
                var jobs = await next.ListOpenJobsAsync(default);
                if (jobs.Count == 0)
                {
                    // Coupure avant le début, ou après la dernière ligne.
                    Assert.Equal(before, bench.Snapshot(Directory.Exists(bench.Destination) ? bench.Destination : bench.Source));
                    continue;
                }

                var job = Assert.Single(jobs);
                var back = crash % 2 == 0 && job.CanRollBack;
                if (back)
                {
                    var report = await next.RollbackAsync((await next.SimulateRollbackAsync(job.Id, default)).Confirm(), null, default);
                    Assert.True(report.Outcome == ActionOutcome.Succeeded, $"{crash} {kind} : {report.Summary}");
                    Assert.Equal(before, bench.Snapshot(bench.Source));
                    Assert.False(Directory.Exists(bench.Destination));
                }
                else
                {
                    if (job.CanResume)
                    {
                        var report = await next.ResumeAsync(job.Id, null, default);
                        Assert.True(report.Outcome == ActionOutcome.Succeeded, $"{crash} {kind} : {report.Summary}");
                    }

                    if ((await next.ListOpenJobsAsync(default)).Count > 0)
                    {
                        await next.FinalizeAsync((await next.SimulateFinalizeAsync(job.Id, default)).Confirm(), null, default);
                    }

                    Assert.Equal(before, bench.Snapshot(bench.Destination));
                }

                Assert.Empty(await next.ListOpenJobsAsync(default));
                bench.AssertNoTemporary();
            }
        }
    }

    private sealed class Bench
    {
        private readonly TempFolder _temp;

        public Bench(TempFolder temp, bool knownFolder, bool leaveLink)
        {
            _temp = temp;
            Source = temp.Folder("source\\Projets");
            Target = temp.Folder("cible");
            Destination = Path.Combine(Target, "Projets");
            temp.File("source\\Projets\\Sous\\rapport été.txt", "chiffres");
            temp.File("source\\Projets\\vide.txt", string.Empty);
            temp.Folder("source\\Projets\\Dossier vide");
            var downloaded = temp.File("source\\Projets\\téléchargé.txt", "depuis internet");
            File.WriteAllText(downloaded + ":Zone.Identifier", "ZoneId=3");
            File.SetLastWriteTimeUtc(downloaded, new DateTime(2010, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            File.SetAttributes(downloaded, FileAttributes.ReadOnly);
            var deep = Path.Combine(Source, new string('p', 120), new string('q', 120));
            Directory.CreateDirectory(ExtendedPath.Add(deep));
            File.WriteAllText(ExtendedPath.Add(Path.Combine(deep, "profond.txt")), "très profond");
            KnownFolders = new(Source) { IsListed = knownFolder };
            Request = new()
            {
                Kind = knownFolder ? MoveKind.KnownFolder : MoveKind.UserItem,
                KnownFolder = knownFolder ? KnownFolderId.Documents : null,
                SourcePath = Source,
                DestinationDirectory = Target,
                LeaveLink = leaveLink,
            };
        }

        public string Source { get; }

        public string Target { get; }

        public string Destination { get; }

        public MoveRequest Request { get; }

        public OneKnownFolder KnownFolders { get; }

        public MoveService Start(FaultInjector? faults = null)
        {
            faults ??= new FaultInjector();
            var resolver = new WindowsPathResolver();
            var storage = new FakeStorage();
            var root = Path.GetPathRoot(Source)!;
            storage.SourceVolume = storage.SourceVolume with { Root = root };
            storage.TargetVolume = storage.TargetVolume with { Root = root };
            KnownFolders.Faults = faults;
            return new(new MoveDependencies
            {
                Guard = new PathGuard(new WindowsSystemLocations(), resolver),
                Resolver = resolver,
                Files = new FaultyFileSystem(new WindowsMoveFileSystem(), faults),
                Journals = new FaultyJournalStorage(new FileMoveJournalStorage(_temp.Combine("journal")), faults),
                KnownFolders = KnownFolders,
                OneDrive = new FakeOneDrive(),
                Games = new FakeGames(),
                Storage = storage,
                FileUsers = new WindowsFileUserInspector(),
                History = new FakeHistory(),
                Policy = new() { AllowSameVolume = true },
            });
        }

        public async Task<MoveJob> MoveAsync(MoveService service, MoveRequest? request = null)
        {
            var simulation = await service.SimulateAsync(request ?? Request, null, default);
            Assert.Empty(simulation.Recap.Blockers);
            var report = await service.ExecuteAsync(simulation.Confirm(), null, default);
            Assert.True(report.Outcome == ActionOutcome.Succeeded, report.Summary + string.Join(" | ", report.Issues));
            var job = Assert.Single(await service.ListOpenJobsAsync(default));
            Assert.Equal(MoveStage.AwaitingConfirmation, job.Stage);
            return job;
        }

        /// <summary>Contenu, dates, attributs et flux, sans suivre de lien.</summary>
        public SortedDictionary<string, string> Snapshot(string root)
        {
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
            var extended = ExtendedPath.Add(root);
            foreach (var file in Directory.EnumerateFiles(extended, "*", options))
            {
                var relative = Path.GetRelativePath(extended, file);
                var zone = file + ":Zone.Identifier";
                result[relative] = string.Join(
                    '|',
                    File.ReadAllText(file),
                    File.GetLastWriteTimeUtc(file).Ticks,
                    File.GetCreationTimeUtc(file).Ticks,
                    File.GetAttributes(file) & FileAttributes.ReadOnly,
                    File.Exists(zone) ? File.ReadAllText(zone) : "aucun flux");
            }

            foreach (var folder in Directory.EnumerateDirectories(extended, "*", options))
            {
                result[Path.GetRelativePath(extended, folder) + "\\"] = Directory.GetLastWriteTimeUtc(folder).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return result;
        }

        public void AssertNoTemporary() =>
            Assert.DoesNotContain(
                Directory.EnumerateDirectories(ExtendedPath.Add(_temp.Path), "*", new EnumerationOptions { RecurseSubdirectories = true }),
                d => d.Contains(".pcopt-", StringComparison.Ordinal));
    }

    /// <summary>Registre fictif d'un seul dossier Windows.</summary>
    private sealed class OneKnownFolder(string path) : IKnownFolderService
    {
        public string Path { get; set; } = path;

        public bool IsListed { get; set; } = true;

        public FaultInjector Faults { get; set; } = new();

        public IReadOnlyList<KnownFolder> List() =>
            IsListed ? [new() { Id = KnownFolderId.Documents, DisplayName = "Documents", CurrentPath = Path }] : [];

        public string GetPath(KnownFolderId id)
        {
            Faults.Read();
            return Path;
        }

        public void SetPath(KnownFolderId id, string path) => Faults.Write("dossier Windows", () => Path = path);
    }

    /// <summary>Vrai système de fichiers, coupé avant ou après chaque écriture.</summary>
    private sealed class FaultyFileSystem(IMoveFileSystem inner, FaultInjector faults) : IMoveFileSystem
    {
        public MoveEntry? Find(string path) => Read(() => inner.Find(path));

        public IReadOnlyList<MoveEntry> List(string directory) => Read(() => inner.List(directory));

        public MoveVolume? GetVolume(string path) => Read(() => inner.GetVolume(path));

        public MoveAccess Probe(string path) => Read(() => inner.Probe(path));

        public bool CanCreateIn(string directory) => Read(() => inner.CanCreateIn(directory));

        public IPinnedItem Open(string path, PinMode mode) => Read(() => new Pinned(inner.Open(path, mode), faults));

        public void CreateDirectory(string path) => faults.Write("dossier", () => inner.CreateDirectory(path));

        public void WriteNewFile(string path, ReadOnlySpan<byte> content)
        {
            var bytes = content.ToArray();
            faults.Write("écriture", () => inner.WriteNewFile(path, bytes));
        }

        public void CopyFile(IPinnedItem source, string destination, Action<long>? bytesCopied, CancellationToken cancellationToken) =>
            faults.Write("copie", () => inner.CopyFile(((Pinned)source).Inner, destination, bytesCopied, cancellationToken));

        public void CopyDirectoryMetadata(string source, string destination) =>
            faults.Write("droits", () => inner.CopyDirectoryMetadata(source, destination));

        public void Rename(string source, string destination) => faults.Write("renommage", () => inner.Rename(source, destination));

        public void SetJunction(string emptyDirectory, string target) => faults.Write("lien", () => inner.SetJunction(emptyDirectory, target));

        private T Read<T>(Func<T> action)
        {
            faults.Read();
            return action();
        }

        private sealed class Pinned(IPinnedItem inner, FaultInjector faults) : IPinnedItem
        {
            public IPinnedItem Inner => inner;

            public MoveEntry Entry => inner.Entry;

            public string FinalPath => inner.FinalPath;

            public string Identity => inner.Identity;

            public bool IsReadFromDisk => inner.IsReadFromDisk;

            public FileFingerprint ComputeFingerprint(Action<long>? bytesRead, CancellationToken cancellationToken) =>
                inner.ComputeFingerprint(bytesRead, cancellationToken);

            public void Delete() => faults.Write("suppression", inner.Delete);

            public void Dispose() => inner.Dispose();
        }
    }
}
