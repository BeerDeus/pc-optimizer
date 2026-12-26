using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Core.Moving;

public enum MoveErrorKind
{
    Other,
    NotFound,

    /// <summary>Le nom demandé existe déjà : rien n'a été écrasé.</summary>
    NameTaken,
    InUse,
    AccessDenied,
    DiskFull,
    NotEmpty,
}

/// <summary>Échec d'une opération sur fichier, avec une cause exploitable. Le message est affichable tel quel.</summary>
public sealed class MoveIOException(MoveErrorKind kind, string path, string message, Exception? inner = null)
    : IOException(message, inner)
{
    public MoveErrorKind Kind { get; } = kind;

    public string FilePath { get; } = path;
}

/// <summary>
/// Empreinte complète d'un fichier : contenu principal et flux alternatifs (nom → SHA-256).
/// Volontairement sans opérateur d'égalité : il faut dire quel sens de comparaison on veut.
/// </summary>
public sealed class FileFingerprint(long size, string sha256, IReadOnlyDictionary<string, string>? streams = null)
{
    public long Size { get; } = size;

    public string Sha256 { get; } = sha256;

    public IReadOnlyDictionary<string, string>? Streams { get; } = streams is { Count: > 0 } ? streams : null;

    /// <summary>Vrai si tout le contenu de <paramref name="other"/> se retrouve ici à l'identique.</summary>
    public bool Covers(FileFingerprint other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Size == other.Size
            && string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase)
            && (other.Streams is null || other.Streams.All(s => Streams is not null
                && Streams.Any(mine => string.Equals(mine.Key, s.Key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(mine.Value, s.Value, StringComparison.OrdinalIgnoreCase))));
    }

    public bool Matches(FileFingerprint other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Covers(other) && other.Covers(this);
    }
}

/// <summary>Élément vu sans suivre les liens et sans déclencher de téléchargement.</summary>
public sealed record MoveEntry
{
    public required string Name { get; init; }

    public required bool IsDirectory { get; init; }

    public long Size { get; init; }

    public DateTime LastWriteUtc { get; init; }

    /// <summary>Junction, lien symbolique ou point de montage.</summary>
    public bool IsLink { get; init; }

    /// <summary>Cible d'une junction, rempli par <see cref="IMoveFileSystem.Find"/> seulement.</summary>
    public string? LinkTarget { get; init; }

    /// <summary>Fichier géré par OneDrive ou un service équivalent, ou présent seulement en ligne.</summary>
    public bool IsCloud { get; init; }

    public bool IsEncrypted { get; init; }

    /// <summary>Type de fichier particulier dont la lecture directe ne rend pas le vrai contenu.</summary>
    public bool IsSpecial { get; init; }

    public bool IsPlainFile => !IsDirectory && !IsLink && !IsCloud && !IsSpecial;

    public bool IsPlainDirectory => IsDirectory && !IsLink && !IsCloud && !IsSpecial;
}

/// <summary>Résultat d'un essai d'ouverture en lecture et suppression, refermé aussitôt sans rien modifier.</summary>
public sealed record MoveAccess
{
    /// <summary><c>null</c> si l'élément est accessible.</summary>
    public MoveErrorKind? Problem { get; init; }

    public int LinkCount { get; init; } = 1;

    public long? AllocatedSize { get; init; }

    public long AlternateStreamBytes { get; init; }
}

public sealed record MoveVolume
{
    public required string Root { get; init; }

    /// <summary>Numéro de série, pour ne jamais confondre deux disques qui auraient reçu la même lettre.</summary>
    public required string Serial { get; init; }

    public string? FileSystem { get; init; }

    public long? FreeBytes { get; init; }

    public int ClusterSize { get; init; } = 4096;

    public VolumeKind Kind { get; init; }
}

public enum PinMode
{
    /// <summary>Lecture ; personne ne peut modifier le fichier pendant ce temps.</summary>
    Read,

    /// <summary>Comme <see cref="Read"/>, mais le contenu est relu sur le disque et non dans la mémoire de Windows.</summary>
    ReadFromDisk,

    /// <summary>Accès exclusif, lecture et suppression.</summary>
    Delete,
}

/// <summary>
/// Élément « épinglé » : ce qui est contrôlé, relu et supprimé est le même objet, quoi qu'il arrive à son chemin.
/// </summary>
public interface IPinnedItem : IDisposable
{
    MoveEntry Entry { get; }

    /// <summary>Chemin réel, tous liens résolus.</summary>
    string FinalPath { get; }

    /// <summary>Identité physique : deux éléments de même identité sont LE MÊME fichier, jamais une copie.</summary>
    string Identity { get; }

    /// <param name="bytesRead">Reçoit le nombre d'octets lus depuis le dernier appel.</param>
    /// <param name="cancellationToken">Arrêt entre deux blocs.</param>
    FileFingerprint ComputeFingerprint(Action<long>? bytesRead, CancellationToken cancellationToken);

    /// <summary>
    /// Vrai si la dernière empreinte, flux compris, a été lue sur le disque et non dans la mémoire de Windows, qui ne
    /// prouverait rien sur ce qui a été écrit.
    /// </summary>
    bool IsReadFromDisk { get; }

    /// <summary>Supprime cet objet et lui seul. Un dossier non vide est refusé. Nécessite <see cref="PinMode.Delete"/>.</summary>
    void Delete();
}

/// <summary>
/// Petites opérations sur les fichiers, seules utilisées par le moteur de déplacement.
/// Chaque écriture est stricte (échec si le nom existe), sur disque au retour, et signale ses échecs par
/// <see cref="MoveIOException"/>. Aucune ne suit un lien. Il n'existe pas de suppression par chemin.
/// </summary>
public interface IMoveFileSystem
{
    /// <summary><c>null</c> si l'élément n'existe pas ; exception s'il est illisible.</summary>
    MoveEntry? Find(string path);

    IReadOnlyList<MoveEntry> List(string directory);

    /// <summary><c>null</c> si le disque n'est pas branché.</summary>
    MoveVolume? GetVolume(string path);

    MoveAccess Probe(string path);

    /// <summary>Vrai si l'utilisateur a le droit de créer un élément dans ce dossier. Aucun essai réel.</summary>
    bool CanCreateIn(string directory);

    IPinnedItem Open(string path, PinMode mode);

    void CreateDirectory(string path);

    void WriteNewFile(string path, ReadOnlySpan<byte> content);

    /// <summary>
    /// Copie contenu, flux alternatifs, dates, attributs et droits explicites, puis vide les tampons sur le disque.
    /// Un échec peut laisser un fichier incomplet à la destination.
    /// </summary>
    void CopyFile(IPinnedItem source, string destination, Action<long>? bytesCopied, CancellationToken cancellationToken);

    /// <summary>Reporte dates, attributs et droits explicites d'un dossier sur un dossier existant.</summary>
    void CopyDirectoryMetadata(string source, string destination);

    /// <summary>Renommage atomique sur le même volume, sans jamais écraser.</summary>
    void Rename(string source, string destination);

    /// <summary>Transforme un dossier existant et VIDE en junction.</summary>
    void SetJunction(string emptyDirectory, string target);
}

/// <summary>Programmes qui utilisent des fichiers, pour dire à l'utilisateur lequel fermer.</summary>
public interface IFileUserInspector
{
    /// <summary>Noms lisibles, liste vide si inconnu. Ne lève pas d'exception.</summary>
    IReadOnlyList<string> FindPrograms(IReadOnlyList<string> paths);
}
