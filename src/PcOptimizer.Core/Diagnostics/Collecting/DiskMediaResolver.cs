namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>Décide si un disque est un SSD ou un disque dur. En cas de doute ou de contradiction : inconnu.</summary>
public static class DiskMediaResolver
{
    /// <param name="bus">Connexion du disque.</param>
    /// <param name="seekPenalty">Vrai si le disque annonce un temps de déplacement de tête (disque dur).</param>
    /// <param name="supportsTrim">Vrai si le disque accepte TRIM.</param>
    /// <param name="windowsMedia">Avis de Windows.</param>
    /// <param name="removableMedia">Support amovible (clé, carte).</param>
    public static MediaKind Resolve(
        BusKind bus, bool? seekPenalty, bool? supportsTrim, MediaKind windowsMedia, bool removableMedia)
    {
        switch (bus)
        {
            case BusKind.Virtual:
                return MediaKind.Unknown;
            case BusKind.Nvme:
                return MediaKind.Ssd;
            case BusKind.Raid:
                // Un contrôleur RAID masque les vrais disques, sauf quand plusieurs réponses concordent
                // (cas courant des portables où le mode RAID d'Intel ne porte qu'un seul SSD).
                return (seekPenalty, windowsMedia) switch
                {
                    (false, MediaKind.Ssd) => MediaKind.Ssd,
                    (false, MediaKind.Unknown) when supportsTrim == true => MediaKind.Ssd,
                    (true, MediaKind.Hdd) => MediaKind.Hdd,
                    _ => MediaKind.Unknown,
                };
        }

        if (removableMedia || bus == BusKind.Sd)
        {
            // Une clé ou une carte n'est ni un disque dur ni un SSD, quoi qu'elle réponde.
            return MediaKind.Unknown;
        }

        var measured = seekPenalty switch
        {
            false => MediaKind.Ssd,
            true => MediaKind.Hdd,
            null => MediaKind.Unknown,
        };
        if (measured != MediaKind.Unknown)
        {
            return windowsMedia == MediaKind.Unknown || windowsMedia == measured ? measured : MediaKind.Unknown;
        }

        if (windowsMedia != MediaKind.Unknown)
        {
            return windowsMedia;
        }

        // Certains disques durs récents acceptent aussi TRIM, surtout en USB : l'indice ne vaut qu'en SATA, faute de mieux.
        return supportsTrim == true && bus == BusKind.Sata ? MediaKind.Ssd : MediaKind.Unknown;
    }
}
