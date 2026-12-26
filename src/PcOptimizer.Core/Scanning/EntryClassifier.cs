namespace PcOptimizer.Core.Scanning;

public readonly record struct EntryTraits(bool IsLink, bool IsCloudOnly);

/// <summary>
/// Interprète les attributs et le tag de reparse d'une entrée. Un tag n'est pas toujours un lien : OneDrive,
/// la compression du système, la déduplication et les alias du Microsoft Store en posent aussi sur de vrais fichiers.
/// </summary>
public static class EntryClassifier
{
    public const uint AttributeHidden = 0x2;
    public const uint AttributeSystem = 0x4;
    public const uint AttributeDirectory = 0x10;
    public const uint AttributeReparsePoint = 0x400;
    public const uint AttributeOffline = 0x1000;
    public const uint AttributeRecallOnOpen = 0x4_0000;
    public const uint AttributeRecallOnDataAccess = 0x40_0000;

    /// <summary>« Name surrogate » : le tag désigne un autre emplacement (junction, lien symbolique, point de montage).</summary>
    private const uint NameSurrogateBit = 0x2000_0000;

    private const uint CloudTag = 0x9000_001A;
    private const uint CloudTagMask = 0xFFFF_0FFF;

    /// <param name="attributes">Attributs Windows de l'entrée.</param>
    /// <param name="reparseTag">Ignoré si l'attribut « reparse point » est absent (le champ contient alors autre chose).</param>
    public static EntryTraits Classify(uint attributes, uint reparseTag)
    {
        if (IsLink(attributes, reparseTag))
        {
            return new(IsLink: true, IsCloudOnly: false);
        }

        // Un dossier OneDrive déjà rempli peut porter OFFLINE ou RECALL_ON_DATA_ACCESS : le lister reste local.
        // Seul RECALL_ON_OPEN signale un contenu qu'il faudrait demander au réseau.
        var recall = (attributes & AttributeDirectory) != 0
            ? AttributeRecallOnOpen
            : AttributeRecallOnOpen | AttributeRecallOnDataAccess | AttributeOffline;
        return new(IsLink: false, IsCloudOnly: (attributes & recall) != 0);
    }

    public static bool IsLink(uint attributes, uint reparseTag) =>
        (attributes & AttributeReparsePoint) != 0 && (reparseTag & NameSurrogateBit) != 0;

    public static bool IsCloudTag(uint reparseTag) => (reparseTag & CloudTagMask) == CloudTag;

    /// <summary>
    /// Vrai si un handle ouvert sans suivre le tag de reparse donne bien le contenu du fichier. Pour un fichier
    /// dédupliqué, par exemple, ce handle lirait des zéros : deux fichiers différents paraîtraient identiques.
    /// </summary>
    public static bool IsContentReadable(uint attributes, uint reparseTag)
    {
        if ((attributes & AttributeDirectory) != 0 || Classify(attributes, reparseTag) is { IsLink: true } or { IsCloudOnly: true })
        {
            return false;
        }

        return (attributes & AttributeReparsePoint) == 0 || IsCloudTag(reparseTag);
    }
}
