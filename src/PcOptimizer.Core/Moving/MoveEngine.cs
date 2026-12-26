using System.Runtime.InteropServices;
using System.Text;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Arrêt propre, entre deux effets, avec une explication pour l'utilisateur.</summary>
internal sealed class MoveFailedException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Exécute un déplacement. Règle unique : écrire l'intention au journal, agir, écrire le résultat. Toute méthode peut
/// être rejouée depuis le début : elle regarde d'abord ce qui existe vraiment sur le disque. Voir docs/DEPLACEMENT.md.
/// </summary>
internal sealed partial class MoveEngine(
    IMoveFileSystem files,
    IPathGuard guard,
    IKnownFolderService knownFolders,
    MoveJournal journal,
    MoveProgress progress)
{
    private const int MaxCopyAttempts = 3;
    private const int MaxComplementRounds = 3;
    private const int BatchFiles = 64;
    private const long BatchBytes = 256L * 1024 * 1024;

    private MoveJobState State => journal.State;

    private MovePlan Plan => State.Plan;

    /// <summary>Faux si une copie n'a pu être relue qu'à travers la mémoire de Windows.</summary>
    public bool CopiesReadFromDisk { get; private set; } = true;

    /// <summary>Copies différentes de l'original parce qu'elles étaient déjà en service.</summary>
    public int ChangedCopies { get; private set; }

    /// <summary>Copie, vérification, nom final, bascule. S'arrête à <see cref="MoveStage.AwaitingConfirmation"/>.</summary>
    /// <param name="resuming">Vrai après une interruption : tout ce qui était « fait » est revérifié.</param>
    /// <param name="cancellationToken">Pris en compte jusqu'à la bascule, qui est brève et va toujours à son terme.</param>
    public void RunForward(bool resuming, CancellationToken cancellationToken)
    {
        if (State.Stage is not (MoveStage.Planned or MoveStage.Copying or MoveStage.Verified or MoveStage.Promoted or MoveStage.AwaitingConfirmation))
        {
            throw new MoveFailedException("Ce déplacement n'est plus à l'étape de copie.");
        }

        RequireVolumes();
        RequireAllowed();
        RepairPromotion();
        if (!IsPromoted())
        {
            EnsureContainer();
            EnsureTree();
            if (resuming)
            {
                RecheckPartialCopies(cancellationToken);
            }

            CopyPending(cancellationToken);
            Complement(cancellationToken);
            CopyMetadata(cancellationToken);
            journal.Write(new(MoveEvent.Verified));
            Promote(cancellationToken);
        }
        else
        {
            SealPromotion();
            RecheckPromotedCopies(cancellationToken);
        }

        RemoveContainer();
        RequireVolumes();
        Switch();
        journal.Write(new(MoveEvent.Switched));
    }

    private static string At(string root, string relative) => MoveNames.Join(root, relative);

    /// <summary>Pour un fichier seul, la racine EST le fichier.</summary>
    private string At(string root, JobFile file) => Plan.IsDirectory ? At(root, file.RelativePath) : root;

    private void Note(string item, string reason) => journal.Write(new(MoveEvent.Noted) { Issue = new(item, reason) });

    private void RequireVolumes()
    {
        RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
        RequireVolume(Plan.DestinationPath, Plan.DestinationVolumeSerial, "de destination");
    }

    private void RequireVolume(string path, string? serial, string role)
    {
        if (!IsVolumePresent(path, serial))
        {
            throw new MoveFailedException(
                $"Le disque {role} ({path[..2]}) n'est pas branché, ou un autre disque a pris sa place. Rebranchez-le puis reprenez.");
        }
    }

    private bool IsVolumePresent(string path, string? serial) =>
        serial is not null && files.GetVolume(MoveNames.Parent(path)) is { } volume
        && string.Equals(volume.Serial, serial, StringComparison.OrdinalIgnoreCase);

    private void RequireAllowed()
    {
        Require(guard.CheckMoveDestination(State.DestinationPath));
        Require(guard.CheckMoveDestination(State.PartialPath));
        if (files.Find(Plan.SourcePath) is { IsLink: false })
        {
            Require(guard.CheckMoveSource(Plan.SourcePath));
        }
    }

    private static void Require(GuardVerdict verdict)
    {
        if (!verdict.IsAllowed)
        {
            throw new MoveFailedException(verdict.Message);
        }
    }

    /// <summary>
    /// Seul le disque dit si la copie a reçu son nom final : le renommage est atomique, donc tant que le contenu est dans
    /// le dossier temporaire, l'élément qui porterait le nom final n'est pas à nous.
    /// </summary>
    private bool IsPromoted()
    {
        if (!State.PromoteStarted || files.Find(State.PayloadPath) is not null)
        {
            return false;
        }

        if (files.Find(State.DestinationPath) is not null)
        {
            return true;
        }

        RequireVolumes();
        throw new MoveFailedException("La copie est introuvable sur le disque de destination : annulez ce déplacement.");
    }

    /// <summary>
    /// Une coupure de courant peut effacer le renommage final sur le disque cible alors que le journal, sur un autre disque,
    /// le dit fait et que la suite s'est appuyée dessus. Le contenu est alors resté dans le dossier temporaire : on le renomme.
    /// </summary>
    private void RepairPromotion()
    {
        var wasPromoted = State.Stage is MoveStage.Promoted or MoveStage.AwaitingConfirmation or MoveStage.DeletingOriginals
            || (State.Stage == MoveStage.RollingBack && State.RollbackOfPromoted);
        if (!wasPromoted || files.Find(State.PayloadPath) is null)
        {
            return;
        }

        if (files.Find(State.DestinationPath) is not null)
        {
            throw new MoveFailedException($"Un autre élément occupe la place de la copie : {State.DestinationPath}. Renommez-le, puis reprenez.");
        }

        Require(guard.CheckMoveDestination(State.DestinationPath));
        journal.Write(new(MoveEvent.PromoteRepaired) { Path = State.DestinationPath });
        files.Rename(State.PayloadPath, State.DestinationPath);
        SealPromotion();
    }

    private void SealPromotion()
    {
        if (files.Find(State.PartialPath) is { IsPlainDirectory: true })
        {
            Seal(State.SealPath, deleteAfter: false);
        }
    }

    /// <summary>
    /// Avant de clore le journal : les derniers renommages et suppressions des deux disques sont physiquement écrits. Sans
    /// cela, une coupure pourrait les effacer alors que plus rien ne les surveille.
    /// </summary>
    private void SealBothSides()
    {
        Seal(State.OriginalAsidePath + ".fin", deleteAfter: true);
        if (IsVolumePresent(Plan.DestinationPath, Plan.DestinationVolumeSerial))
        {
            Seal(State.PartialPath + ".fin", deleteAfter: true);
        }
    }

    /// <summary>
    /// Un renommage ou une suppression n'est écrit physiquement que plus tard, mais toujours avant le contenu d'un fichier
    /// créé ensuite sur le même disque et vidé. Créer un petit fichier suffit donc à tout fixer.
    /// </summary>
    private void Seal(string path, bool deleteAfter)
    {
        try
        {
            RemoveSeal(path);
            if (files.Find(path) is not null)
            {
                return;
            }

            files.WriteNewFile(path, MarkerContent());
            if (deleteAfter)
            {
                RemoveSeal(path);
            }
        }
        catch (MoveIOException)
        {
            // Dossier parent protégé ou disque plein. Seule une coupure dans les secondes qui suivent aurait un effet, sans
            // perte de fichier : la reprise regarde toujours le disque.
        }
    }

    private void RemoveSeal(string path)
    {
        if (files.Find(path) is not { IsPlainFile: true } entry || entry.Size > MarkerContent().Length)
        {
            return;
        }

        using var seal = files.Open(path, PinMode.Delete);
        if (WindowsPath.AreEqual(seal.FinalPath, path) && guard.CheckMoveDestination(seal.FinalPath).IsAllowed)
        {
            seal.Delete();
        }
    }

    private byte[] MarkerContent() =>
        Encoding.UTF8.GetBytes(
            $"Copie temporaire de PC Optimizer, déplacement {Plan.JobId:N}. Ouvrez PC Optimizer, écran Déplacement, pour reprendre ou annuler.\r\n");

    private void EnsureContainer()
    {
        var fresh = !State.ContainerStarted;
        if (fresh)
        {
            journal.Write(new(MoveEvent.ContainerIntent) { Path = State.PartialPath });
        }

        var existing = files.Find(State.PartialPath);
        if (existing is not null && (fresh || !existing.IsPlainDirectory))
        {
            throw new MoveFailedException("Un autre élément occupe le dossier de copie temporaire : " + State.PartialPath);
        }

        if (existing is null)
        {
            files.CreateDirectory(State.PartialPath);
        }

        if (existing is null || !HasMarker())
        {
            WriteMarker();
        }

        if (!State.ContainerReady)
        {
            journal.Write(new(MoveEvent.ContainerDone));
        }
    }

    private bool HasMarker()
    {
        if (files.Find(State.MarkerPath) is not { IsPlainFile: true })
        {
            return false;
        }

        using var marker = files.Open(State.MarkerPath, PinMode.Read);
        return IsMarker(marker);
    }

    private bool IsMarker(IPinnedItem marker)
    {
        var expected = MarkerContent();
        return marker.Entry.IsPlainFile && marker.Entry.Size == expected.Length && string.Equals(
            marker.ComputeFingerprint(null, CancellationToken.None).Sha256,
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(expected)),
            StringComparison.OrdinalIgnoreCase);
    }

    private void WriteMarker()
    {
        // Le dossier n'est adopté que vide, ou avec notre marqueur coupé en pleine écriture.
        var content = files.List(State.PartialPath);
        if (content.Any(e => !string.Equals(e.Name, MoveNames.MarkerName(Plan.JobId), WindowsPath.Comparison)))
        {
            throw new MoveFailedException("Le dossier de copie temporaire contient des éléments inconnus : " + State.PartialPath);
        }

        if (content.Count > 0)
        {
            using var torn = files.Open(State.MarkerPath, PinMode.Delete);
            torn.Delete();
        }

        files.WriteNewFile(State.MarkerPath, MarkerContent());
    }

    private void EnsureTree()
    {
        if (!Plan.IsDirectory)
        {
            return;
        }

        if (!State.TreeStarted)
        {
            journal.Write(new(MoveEvent.TreeIntent));
        }

        EnsureDirectory(State.PayloadPath);
        foreach (var directory in State.Directories)
        {
            EnsureDirectory(At(State.PayloadPath, directory));
        }
    }

    private void EnsureDirectory(string path)
    {
        switch (files.Find(path))
        {
            case null:
                files.CreateDirectory(path);
                break;
            case { IsPlainDirectory: true }:
                break;
            default:
                throw new MoveFailedException("Un fichier et un dossier portent le même nom : " + path);
        }
    }

    /// <summary>Après une interruption, une copie « faite » n'est crue que relue.</summary>
    private void RecheckPartialCopies(CancellationToken cancellationToken)
    {
        foreach (var file in FindDamagedCopies(State.PayloadPath, cancellationToken))
        {
            journal.Write(new(MoveEvent.CopyDiscardIntent) { Index = file.Index });
        }
    }

    /// <summary>
    /// Même contrôle quand la copie porte déjà son nom final. Avant la bascule, un écart est un échec. Après, l'utilisateur
    /// a pu travailler dessus : l'écart est signalé, et la confirmation gardera l'original.
    /// </summary>
    private void RecheckPromotedCopies(CancellationToken cancellationToken)
    {
        var isInService = IsSwitched();
        foreach (var file in FindDamagedCopies(State.DestinationPath, cancellationToken))
        {
            if (!isInService)
            {
                throw new MoveFailedException(
                    $"« {file.RelativePath} » a changé ou disparu dans la copie avant sa mise en service. Annulez ce déplacement, puis recommencez.");
            }

            ChangedCopies++;
            Note(file.RelativePath, "La copie a changé depuis sa mise en service : elle est différente de l'original.");
        }
    }

    private IEnumerable<JobFile> FindDamagedCopies(string root, CancellationToken cancellationToken)
    {
        progress.Start("Vérification de ce qui est déjà copié", State.Files.Where(f => f.Status == JobFileStatus.Copied).Sum(f => f.Size));
        foreach (var file in State.Files.Where(f => f.Status == JobFileStatus.Copied).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Item(file.RelativePath);
            if (!IsCopyIntact(root, file, cancellationToken))
            {
                RequireVolumes();
                yield return file;
            }
        }
    }

    private bool IsCopyIntact(string root, JobFile file, CancellationToken cancellationToken)
    {
        var path = At(root, file);
        return files.Find(path) is { IsPlainFile: true } entry && entry.Size == file.Size && file.Fingerprint is not null
            && file.Fingerprint.Matches(ReadCopy(path, cancellationToken));
    }

    private void CopyPending(CancellationToken cancellationToken)
    {
        var pending = State.Files.Where(f => f.Status == JobFileStatus.Pending).ToList();

        // Chaque octet est copié, puis relu à la source, puis relu à la destination.
        progress.Start("Copie et vérification", pending.Sum(f => f.Size) * 3);
        foreach (var batch in Batches(pending))
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.Write(new(MoveEvent.CopyIntent) { Indexes = [.. batch.Select(f => f.Index)] });
            foreach (var file in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Item(file.RelativePath);
                CopyFile(file, cancellationToken);
            }
        }
    }

    /// <summary>Une intention couvre un petit lot : autant de sûreté, beaucoup moins d'attente sur le disque.</summary>
    private static IEnumerable<List<JobFile>> Batches(IReadOnlyList<JobFile> source)
    {
        var batch = new List<JobFile>();
        long bytes = 0;
        foreach (var file in source)
        {
            batch.Add(file);
            bytes += file.Size;
            if (batch.Count == BatchFiles || bytes >= BatchBytes)
            {
                yield return batch;
                batch = [];
                bytes = 0;
            }
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    private void CopyFile(JobFile file, CancellationToken cancellationToken)
    {
        var source = At(Plan.SourcePath, file);
        var destination = At(State.PayloadPath, file);
        var changed = false;

        // Copie fidèle d'une version déjà remplacée à la source, faite par un essai précédent.
        FileFingerprint? outdated = null;
        var hasCopied = false;
        for (var attempt = 1; attempt <= MaxCopyAttempts; attempt++)
        {
            var entry = files.Find(source);
            if (entry is null)
            {
                // Un disque débranché rend tout « introuvable » : ce n'est pas un fichier supprimé.
                RequireVolumes();
                if (files.Find(source) is null)
                {
                    Vanished(file, destination);
                    return;
                }

                continue;
            }

            if (!entry.IsPlainFile || MoveTree.Obstacle(entry) is not null)
            {
                throw new MoveFailedException($"« {file.RelativePath} » a été remplacé par un élément qui ne peut pas être copié.");
            }

            // L'original d'abord : s'il est illisible, l'exemplaire déjà copié ne doit pas bouger.
            using var pinned = files.Open(source, PinMode.Read);
            if (!WindowsPath.AreEqual(pinned.FinalPath, source) || !pinned.Entry.IsPlainFile)
            {
                throw new MoveFailedException($"« {file.RelativePath} » a changé d'emplacement pendant la copie.");
            }

            MakeRoom(file, pinned, destination, outdated, isOwnFragment: hasCopied, cancellationToken);
            hasCopied = true;
            files.CopyFile(pinned, destination, progress.Add, cancellationToken);
            var original = pinned.ComputeFingerprint(progress.Add, cancellationToken);
            var copied = ReadCopy(destination, cancellationToken);
            changed = files.Find(source) is not { } after
                || after.Size != pinned.Entry.Size || after.LastWriteUtc != pinned.Entry.LastWriteUtc;
            var isFaithful = original.Matches(copied);
            if (!changed && isFaithful)
            {
                journal.Write(new(MoveEvent.CopyDone)
                {
                    Index = file.Index,
                    Size = pinned.Entry.Size,
                    LastWriteUtc = pinned.Entry.LastWriteUtc,
                    Fingerprint = original,
                });
                return;
            }

            outdated = isFaithful ? original : null;
        }

        throw new MoveFailedException(changed
            ? $"« {file.RelativePath} » est modifié en permanence par un programme. Fermez-le puis reprenez."
            : $"La copie de « {file.RelativePath} » est différente de l'original, {MaxCopyAttempts} fois de suite. Le disque de destination est peut-être défectueux.");
    }

    private FileFingerprint ReadCopy(string path, CancellationToken cancellationToken)
    {
        using var copy = files.Open(path, PinMode.ReadFromDisk);
        var fingerprint = copy.ComputeFingerprint(progress.Add, cancellationToken);
        CopiesReadFromDisk &= copy.IsReadFromDisk;
        return fingerprint;
    }

    private void Vanished(JobFile file, string destination)
    {
        var fragment = files.Find(destination) is not null;
        journal.Write(new(MoveEvent.FileVanished)
        {
            Index = file.Index,
            Issue = new(file.RelativePath, fragment
                ? "Supprimé de l'emplacement d'origine pendant la copie. Un exemplaire, peut-être incomplet, est conservé dans la copie."
                : "Supprimé de l'emplacement d'origine avant d'avoir été copié."),
        });
    }

    /// <summary>
    /// Libère la place d'une copie à refaire. L'exemplaire présent n'est retiré que si l'original, tenu ouvert, contient
    /// toujours ce qui avait été copié. Sinon cet exemplaire est peut-être le dernier de sa version : il change de nom.
    /// </summary>
    private void MakeRoom(
        JobFile file, IPinnedItem original, string destination, FileFingerprint? outdated, bool isOwnFragment, CancellationToken cancellationToken)
    {
        var validated = outdated ?? file.Fingerprint;
        var isUnchanged = original.Entry.Size == file.Size && original.Entry.LastWriteUtc == file.LastWriteUtc;
        if (files.Find(destination) is not null)
        {
            if (State.SetAside.Contains(file.RelativePath))
            {
                throw new MoveFailedException($"« {file.RelativePath} » porte le nom d'une copie précédente gardée par sécurité. Renommez l'original.");
            }

            // Le compte rendu a promis de garder l'exemplaire d'un fichier supprimé pendant la copie, puis recréé sous ce nom.
            var isPromised = State.Files.Any(f => f.Status == JobFileStatus.Vanished
                && string.Equals(f.RelativePath, file.RelativePath, StringComparison.OrdinalIgnoreCase));
            var isRedundant = isPromised ? false : validated is null
                ? isUnchanged || isOwnFragment
                : original.ComputeFingerprint(null, cancellationToken).Covers(validated);
            if (isRedundant)
            {
                DiscardFragment(destination);
            }
            else
            {
                SetAside(file, destination, validated is not null);
            }
        }

        if (file.Fingerprint is not null || !isUnchanged)
        {
            journal.Write(new(MoveEvent.CopyCleared)
            {
                Index = file.Index,
                Size = original.Entry.Size,
                LastWriteUtc = original.Entry.LastWriteUtc,
            });
        }
    }

    private void SetAside(JobFile file, string destination, bool isComplete)
    {
        // Un fichier seul est copié sous un nom technique : l'exemplaire gardé reprend le sien, dans le dossier temporaire.
        var name = MoveNames.PreviousCopy(MoveNames.Leaf(Plan.IsDirectory ? file.RelativePath : Plan.SourcePath));
        var known = State.Files.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = MoveNames.Parent(destination);
        var relativeFolder = Plan.IsDirectory && file.RelativePath.Contains('\\', StringComparison.Ordinal) ? MoveNames.Parent(file.RelativePath) : string.Empty;
        string place, relative;
        var number = 1;
        do
        {
            var candidate = number == 1 ? name : MoveNames.Numbered(name, number, isDirectory: false);
            place = MoveNames.Join(folder, candidate);
            relative = relativeFolder.Length == 0 ? candidate : MoveNames.Join(relativeFolder, candidate);
            number++;
        }
        while (known.Contains(relative) || files.Find(place) is not null);

        journal.Write(new(MoveEvent.CopySetAside)
        {
            Index = file.Index,
            Path = relative,
            Issue = new(
                Plan.IsDirectory ? relative : place,
                $"L'original a changé depuis : la copie précédente{(isComplete ? string.Empty : ", peut-être incomplète,")} est gardée sous ce nom."),
        });
        files.Rename(destination, place);
    }

    /// <summary>Retire un exemplaire du dossier temporaire du déplacement, et de nulle part ailleurs.</summary>
    private void DiscardFragment(string path)
    {
        using var partial = files.Open(path, PinMode.Delete);
        if (!partial.Entry.IsPlainFile || !WindowsPath.AreEqual(partial.FinalPath, path)
            || !WindowsPath.IsStrictlyUnder(partial.FinalPath, State.PartialPath))
        {
            throw new MoveFailedException("Un élément inattendu se trouve dans le dossier de copie temporaire : " + path);
        }

        Require(guard.CheckMoveDestination(partial.FinalPath));
        partial.Delete();
    }

    /// <summary>
    /// Compare une dernière fois l'original au manifeste : ce qui a été ajouté ou modifié pendant la copie est copié à son
    /// tour. Ce qui a été supprimé reste dans la copie et est signalé.
    /// </summary>
    private void Complement(CancellationToken cancellationToken)
    {
        for (var round = 0; ; round++)
        {
            progress.Step("Recherche de fichiers modifiés pendant la copie");
            var difference = Compare(Plan.SourcePath, cancellationToken);
            RequireVolumes();
            foreach (var gone in difference.Gone.Where(f => !State.Issues.Any(i => i.Item == f.RelativePath)))
            {
                Note(gone.RelativePath, "Supprimé de l'emplacement d'origine pendant la copie. La copie est conservée.");
            }

            if (difference.IsEmpty)
            {
                return;
            }

            if (round == MaxComplementRounds)
            {
                throw new MoveFailedException("Des fichiers changent en permanence dans ce dossier. Fermez les programmes qui l'utilisent, puis reprenez.");
            }

            if (difference.Links.Count > 0 && Plan.Request.LeaveLink)
            {
                throw new MoveFailedException("Un lien est apparu dans le dossier pendant la copie. Annulez, puis recommencez.");
            }

            if (difference.Files.Count + difference.Directories.Count + difference.Links.Count > 0)
            {
                journal.Write(new(MoveEvent.ManifestExtended)
                {
                    Files = difference.Files,
                    Directories = difference.Directories,
                    Links = difference.Links,
                });
                EnsureTree();
            }

            foreach (var file in difference.Changed)
            {
                journal.Write(new(MoveEvent.CopyDiscardIntent) { Index = file.Index });
            }

            CopyPending(cancellationToken);
        }
    }

    private sealed record Difference(
        List<ManifestFile> Files, List<string> Directories, List<string> Links, List<JobFile> Changed, List<JobFile> Gone)
    {
        public bool IsEmpty => Files.Count + Directories.Count + Links.Count + Changed.Count == 0;
    }

    /// <param name="root">Emplacement actuel des originaux.</param>
    /// <param name="cancellationToken">Arrêt pendant le parcours.</param>
    private Difference Compare(string root, CancellationToken cancellationToken)
    {
        var entry = files.Find(root);
        RequireVolumes();
        if (entry is null || (Plan.IsDirectory ? !entry.IsPlainDirectory : !entry.IsPlainFile))
        {
            throw new MoveFailedException("L'élément d'origine a été supprimé ou remplacé pendant la copie. La copie déjà faite est conservée.");
        }

        var difference = new Difference([], [], [], [], []);
        if (!Plan.IsDirectory)
        {
            CompareFile(difference, State.Files[^1], new(entry.Name, entry.Size, entry.LastWriteUtc));
            return difference;
        }

        var tree = MoveTree.Scan(files, root, null, cancellationToken);
        if (tree.Obstacles.Count > 0)
        {
            throw new MoveFailedException($"« {tree.Obstacles[0].Item} » : {tree.Obstacles[0].Reason}");
        }

        var known = new Dictionary<string, JobFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in State.Files)
        {
            // Un fichier disparu puis recréé a deux entrées : la dernière fait foi.
            known[file.RelativePath] = file;
        }

        foreach (var found in tree.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!known.TryGetValue(found.RelativePath, out var file) || file.Status == JobFileStatus.Vanished)
            {
                known.Remove(found.RelativePath);
                difference.Files.Add(found);
            }
            else if (files.Find(At(root, file)) is { } current)
            {
                // La liste d'un dossier peut donner une taille ou une date périmée (liens physiques) : seul le fichier fait foi.
                known.Remove(found.RelativePath);
                CompareFile(difference, file, new(found.RelativePath, current.Size, current.LastWriteUtc));
            }
        }

        difference.Gone.AddRange(known.Values.Where(f => f.Status != JobFileStatus.Vanished));
        difference.Directories.AddRange(tree.Directories.Except(State.Directories, StringComparer.OrdinalIgnoreCase));
        difference.Links.AddRange(tree.Links.Except(State.Links, StringComparer.OrdinalIgnoreCase));
        return difference;
    }

    private static void CompareFile(Difference difference, JobFile file, ManifestFile found)
    {
        if (file.Status == JobFileStatus.Copied && (file.Size != found.Size || file.LastWriteUtc != found.LastWriteUtc))
        {
            difference.Changed.Add(file);
        }
        else if (file.Status == JobFileStatus.Vanished)
        {
            difference.Files.Add(found);
        }
    }

    /// <summary>Après les fichiers, et des plus profonds au dossier principal : écrire dans un dossier change sa date.</summary>
    private void CopyMetadata(CancellationToken cancellationToken)
    {
        if (!Plan.IsDirectory)
        {
            return;
        }

        progress.Step("Report des dates et des droits des dossiers");
        for (var i = State.Directories.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = At(Plan.SourcePath, State.Directories[i]);
            if (files.Find(source) is { IsPlainDirectory: true })
            {
                files.CopyDirectoryMetadata(source, At(State.PayloadPath, State.Directories[i]));
            }
        }

        files.CopyDirectoryMetadata(Plan.SourcePath, State.PayloadPath);
    }

    private void Promote(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Step("Mise en place de la copie");
        const int attempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            var destination = MoveNames.FirstFree(files, Plan.DestinationPath, Plan.IsDirectory);
            Require(guard.CheckMoveDestination(destination));
            journal.Write(new(MoveEvent.PromoteIntent) { Path = destination });
            try
            {
                files.Rename(State.PayloadPath, destination);
                break;
            }
            catch (MoveIOException e) when (e.Kind == MoveErrorKind.NameTaken && attempt < attempts)
            {
                // Nom pris entre le contrôle et le renommage : on en choisit un autre, sans rien écraser.
            }
        }

        if (!WindowsPath.AreEqual(State.DestinationPath, Plan.DestinationPath))
        {
            Note(State.DestinationPath, "Le nom prévu a été pris entre-temps : la copie porte ce nom.");
        }

        SealPromotion();
        journal.Write(new(MoveEvent.PromoteDone));
    }

    /// <summary>Retire le dossier temporaire s'il est vide. Un échec n'a aucune conséquence sur les fichiers.</summary>
    private void RemoveContainer()
    {
        if (!State.ContainerStarted || files.Find(State.PartialPath) is not { IsPlainDirectory: true })
        {
            return;
        }

        journal.Write(new(MoveEvent.ContainerRemoveIntent));
        try
        {
            if (files.Find(State.MarkerPath) is not null)
            {
                using var marker = files.Open(State.MarkerPath, PinMode.Delete);
                if (!State.ContainerReady || IsMarker(marker))
                {
                    marker.Delete();
                }
            }

            RemoveSeal(State.SealPath);
            if (!DeleteDirectory(State.PartialPath, guard.CheckMoveDestination))
            {
                Note(State.PartialPath, "Le dossier de copie temporaire contient encore des éléments : il est laissé en place.");
            }
        }
        catch (MoveIOException e)
        {
            Note(State.PartialPath, "Le dossier de copie temporaire n'a pas pu être retiré : " + e.Message);
        }
    }

    /// <summary>Supprime un dossier, seulement s'il est vide : c'est Windows qui le garantit, pas un contrôle préalable.</summary>
    /// <returns>Vrai s'il n'existe plus.</returns>
    private bool DeleteDirectory(string path, Func<string, GuardVerdict> check)
    {
        try
        {
            if (files.Find(path) is { IsPlainDirectory: true } && files.Probe(path).AlternateStreamBytes > 0)
            {
                // Ces données ne sont pas copiées : le dossier qui les porte reste.
                return false;
            }

            using var directory = files.Open(path, PinMode.Delete);
            if (!directory.Entry.IsPlainDirectory || !WindowsPath.AreEqual(directory.FinalPath, path)
                || !check(directory.FinalPath).IsAllowed)
            {
                return false;
            }

            directory.Delete();
            return true;
        }
        catch (MoveIOException e) when (e.Kind == MoveErrorKind.NotFound)
        {
            return true;
        }
        catch (MoveIOException e) when (e.Kind == MoveErrorKind.NotEmpty)
        {
            return false;
        }
    }

    private T UseKnownFolders<T>(Func<IKnownFolderService, T> action)
    {
        try
        {
            return action(knownFolders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException)
        {
            throw new MoveFailedException("Windows n'a pas pu lire ou changer l'emplacement de ce dossier : " + e.Message, e);
        }
    }
}
