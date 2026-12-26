namespace PcOptimizer.Core.Cleaning;

/// <summary>Élément tel que listé par Windows, sans l'ouvrir.</summary>
public sealed record CleanupEntry
{
    public required string Name { get; init; }

    public required bool IsDirectory { get; init; }

    /// <summary>Junction, lien symbolique ou point de montage : jamais suivi.</summary>
    public bool IsLink { get; init; }

    /// <summary>Windows n'a pas dit s'il s'agit d'un lien : ni parcouru, ni supprimé, ni supposé vide.</summary>
    public bool IsUnidentified { get; init; }

    /// <summary>Contenu en ligne : jamais ouvert ni listé.</summary>
    public bool IsCloudOnly { get; init; }

    public long Size { get; init; }

    public DateTimeOffset LastWrite { get; init; }

    public DateTimeOffset Created { get; init; }
}

/// <param name="FinalPath">Chemin réel du dossier listé, lu sur le handle qui a servi à le lister.</param>
public sealed record CleanupFolder(string FinalPath, IReadOnlyList<CleanupEntry> Entries);

public enum CleanupAccess
{
    /// <summary>Lecture des attributs seulement.</summary>
    Inspect,

    /// <summary>Suppression d'un fichier, refusée si un autre programme l'utilise.</summary>
    DeleteFile,

    /// <summary>Suppression d'un dossier vide ou d'un lien.</summary>
    DeleteFolderOrLink,
}

/// <summary>Élément tenu par un handle : ce qui est contrôlé est exactement ce qui est supprimé.</summary>
public interface ICleanupHandle : IDisposable
{
    /// <summary>Chemin réel du handle, sans préfixe « \\?\ ».</summary>
    string FinalPath { get; }

    bool IsDirectory { get; }

    bool IsLink { get; }

    bool IsCloudOnly { get; }

    /// <summary>Place occupée sur le disque (moins que la taille affichée pour un fichier compressé).</summary>
    long SizeOnDisk { get; }

    DateTimeOffset LastWrite { get; }

    DateTimeOffset Created { get; }

    /// <summary>
    /// Dernier changement noté par le système de fichiers lui-même (contenu, dates, nom, emplacement). Contrairement aux
    /// deux autres dates, un installateur qui restaure les dates d'origine ne la recule pas. <c>null</c> = inconnu.
    /// </summary>
    DateTimeOffset? Changed { get; }

    /// <summary>Nombre de noms du fichier : l'espace n'est libéré qu'avec le dernier.</summary>
    uint LinkCount { get; }

    /// <summary>Identité du fichier sur la machine, pour reconnaître deux noms d'un même fichier.</summary>
    (uint Volume, ulong File) Identity { get; }

    void Delete();
}

/// <summary>
/// Accès disque minimal du nettoyage. Aucune méthode ne suit un lien, ne déclenche un téléchargement
/// ni ne supprime par un chemin.
/// </summary>
/// <remarks>
/// Exceptions communes : <see cref="UnauthorizedAccessException"/> (accès refusé), <see cref="FileNotFoundException"/>
/// ou <see cref="DirectoryNotFoundException"/> (disparu), <see cref="IOException"/> (utilisé ou illisible).
/// </remarks>
public interface ICleanupFileSystem
{
    /// <summary>L'appelant doit vérifier <see cref="CleanupFolder.FinalPath"/> : un dossier parent a pu devenir un lien.</summary>
    CleanupFolder List(string directory);

    /// <summary><c>null</c> si l'élément n'existe pas.</summary>
    CleanupEntry? Find(string path);

    ICleanupHandle Open(string path, CleanupAccess access);
}
