using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Scanning;

/// <summary>Une entrée brute renvoyée par le système, sans ouvrir le fichier.</summary>
public readonly record struct RawEntry
{
    public required string Name { get; init; }

    public required bool IsDirectory { get; init; }

    /// <summary>Taille affichée par l'Explorateur.</summary>
    public long LogicalSize { get; init; }

    /// <summary>Place réellement occupée (0 pour un fichier OneDrive « en ligne uniquement »).</summary>
    public long SizeOnDisk { get; init; }

    public DateTimeOffset LastWrite { get; init; }

    public DateTimeOffset Created { get; init; }

    /// <summary>Identifiant du fichier sur le volume, pour ne compter les hardlinks qu'une fois ; 0 = inconnu.</summary>
    public ulong FileId { get; init; }

    /// <summary>Junction, lien symbolique ou point de montage : jamais suivi.</summary>
    public bool IsLink { get; init; }

    /// <summary>
    /// Tag de reparse, ou <c>null</c> si l'entrée n'en a pas. 0 = annoncé mais non communiqué par Windows : nature inconnue.
    /// </summary>
    public uint? ReparseTag { get; init; }

    /// <summary>Contenu en ligne : l'ouvrir déclencherait un téléchargement. Ne jamais lire.</summary>
    public bool IsCloudOnly { get; init; }

    public bool IsHidden { get; init; }

    public bool IsSystem { get; init; }
}

public interface IDirectoryEnumerator
{
    /// <summary>Liste un dossier sans le parcourir en profondeur.</summary>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    /// <exception cref="IOException">Dossier disparu ou illisible.</exception>
    IReadOnlyList<RawEntry> List(string directory);
}

public sealed class FolderNode
{
    public required string Name { get; init; }

    public FolderNode? Parent { get; init; }

    public List<FolderNode> Children { get; } = [];

    /// <summary>Total sur disque, sous-dossiers compris, hardlinks comptés une seule fois.</summary>
    public long SizeOnDisk { get; set; }

    public long FileCount { get; set; }

    /// <summary>Total des fichiers placés directement dans ce dossier.</summary>
    public long OwnFilesSize { get; set; }

    public bool AccessDenied { get; set; }

    /// <summary>Construit sans récursion : l'arborescence peut avoir des milliers de niveaux.</summary>
    public string FullPath
    {
        get
        {
            var chain = new Stack<string>();
            var node = this;
            for (; node.Parent is not null; node = node.Parent)
            {
                chain.Push(node.Name);
            }

            var path = new System.Text.StringBuilder(node.Name);
            foreach (var name in chain)
            {
                if (path.Length > 0 && path[^1] != '\\')
                {
                    path.Append('\\');
                }

                path.Append(name);
            }

            return path.ToString();
        }
    }
}

public sealed record ScannedFile(
    string Path,
    long LogicalSize,
    long SizeOnDisk,
    DateTimeOffset LastWrite,
    ulong FileId,
    bool IsCloudOnly);

public sealed record ScanProgress(double? Fraction, long FilesSeen, long BytesSeen, string? CurrentFolder);

public sealed record ScanResult
{
    public required FolderNode Root { get; init; }

    /// <summary>
    /// Fichiers d'au moins <see cref="ScanOptions.TrackedFileMinBytes"/> (taille affichée ou place occupée), triés par
    /// place occupée décroissante. Un fichier à plusieurs hardlinks n'y figure qu'une fois.
    /// </summary>
    public required IReadOnlyList<ScannedFile> Files { get; init; }

    public long TotalFiles { get; init; }

    public long TotalSizeOnDisk { get; init; }

    /// <summary>Taille des fichiers OneDrive présents seulement en ligne (n'occupent pas le disque).</summary>
    public long CloudOnlyLogicalBytes { get; init; }

    /// <summary>Espace compté en trop évité grâce à la détection des hardlinks.</summary>
    public long HardlinkSavedBytes { get; init; }

    public int DeniedFolders { get; init; }

    /// <summary>Dossiers illisibles pour une autre raison qu'un refus d'accès (erreur du disque, par exemple).</summary>
    public int UnreadableFolders { get; init; }

    /// <summary>Espace occupé selon Windows ; l'écart avec le total scanné est montré honnêtement.</summary>
    public long? VolumeUsedBytes { get; init; }

    public TimeSpan Elapsed { get; init; }
}

public sealed record ScanOptions
{
    public required string Root { get; init; }

    public long TrackedFileMinBytes { get; init; } = 1024 * 1024;

    /// <summary>Espace occupé du volume, pour une progression réelle ; <c>null</c> = inconnu.</summary>
    public long? VolumeUsedBytes { get; init; }
}

public interface IDiskScanner
{
    Task<ScanResult> ScanAsync(ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken cancellationToken);
}

public sealed record DuplicateGroup(string Sha256, long FileSize, IReadOnlyList<ScannedFile> Files)
{
    /// <summary>Espace occupé par les exemplaires en trop.</summary>
    public long WastedBytes => FileSize * (Files.Count - 1);
}

public interface IDuplicateFinder
{
    /// <summary>
    /// Taille, puis hash partiel, puis SHA-256 complet. Ignore les fichiers en ligne et les hardlinks d'un même fichier.
    /// </summary>
    Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        IReadOnlyList<ScannedFile> files,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>Lecture de contenu qui échoue au lieu de déclencher un téléchargement OneDrive.</summary>
public interface ISafeFileReader
{
    /// <exception cref="IOException">Fichier verrouillé, disparu, lien ou fichier en ligne uniquement.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    Stream OpenRead(string path);
}

/// <summary>État d'un fichier à un instant donné ; sert à détecter une modification ou un remplacement.</summary>
public readonly record struct FileStamp(long LogicalSize, DateTimeOffset LastWrite, ulong FileId);

public interface IFileStampReader
{
    /// <summary>État actuel lu sans ouvrir le contenu ; <c>null</c> si le fichier est absent, illisible, en ligne ou un lien.</summary>
    FileStamp? ReadStamp(string path);
}

public readonly record struct TreemapRect(double X, double Y, double Width, double Height);

/// <param name="Folder">Dossier représenté ; pour « Autres » et les fichiers directs, le dossier qui les contient.</param>
/// <param name="Depth">0 pour les éléments directs du dossier affiché.</param>
/// <param name="IsOwnFiles">Fichiers placés directement dans <paramref name="Folder"/>.</param>
public sealed record TreemapTile(FolderNode Folder, TreemapRect Bounds, int Depth, bool IsOwnFiles)
{
    /// <summary>Regroupement « Autres » des éléments trop petits pour être dessinés.</summary>
    public bool IsOthers { get; init; }

    /// <summary>Place occupée représentée par la tuile.</summary>
    public long SizeOnDisk { get; init; }
}
