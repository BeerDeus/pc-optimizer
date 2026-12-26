namespace PcOptimizer.Core.Diagnostics;

/// <summary>
/// Tous les seuils du verdict, au même endroit. Ils sont volontairement prudents : mieux vaut se taire
/// que d'inquiéter l'utilisateur pour rien.
/// </summary>
public static class VerdictThresholds
{
    private const long Gibibyte = 1024L * 1024 * 1024;

    // --- Santé des disques ---

    /// <summary>Usure annoncée par le SSD, en % de sa durée de vie prévue, à partir de laquelle on conseille d'anticiper.</summary>
    public const int DiskWearPercent = 90;

    // --- Mémoire. Windows annonce toujours un peu moins que la capacité vendue (part réservée au graphique et au
    // --- matériel) : les seuils sont donc placés sous 4 Go et 8 Go pour ne pas confondre un « 4 Go » avec « moins de 4 Go ».

    /// <summary>En dessous, il y a moins de 4 Go : insuffisant pour Windows 10 et 11, quoi que fasse l'utilisateur.</summary>
    public const long VeryLowMemoryBytes = (3 * Gibibyte) + (Gibibyte / 4);

    /// <summary>En dessous, il y a moins de 8 Go : un vrai frein seulement si la mémoire est effectivement occupée.</summary>
    public const long LowMemoryBytes = 7 * Gibibyte;

    public const double LowMemoryUsedMedium = 0.65;

    public const double LowMemoryUsedHigh = 0.80;

    /// <summary>Mémoire saturée : part occupée ET reste disponible, car 10 % de 64 Go suffisent largement.</summary>
    public const double SaturatedMemoryUsed = 0.90;

    public const long SaturatedMemoryAvailableBytes = 2 * Gibibyte;

    /// <summary>Mémoire réservée / limite (RAM + fichier d'échange) : au-delà, les programmes risquent d'échouer.</summary>
    public const double SaturatedCommit = 0.90;

    /// <summary>Un seul programme au-dessus de cette part de la RAM est considéré comme LA cause de la saturation.</summary>
    public const double GreedyProgramShare = 0.40;

    /// <summary>Même idée sur un PC de moins de 8 Go, où un programme normal pèse déjà lourd en proportion.</summary>
    public const double GreedyProgramShareLowMemory = 0.50;

    // --- Espace libre sur C:. Relatif ET absolu : 10 % de 4 To n'est pas un problème, 6 Go libres en est toujours un.

    public const double SystemFreeHigh = 0.05;

    public const long SystemFreeHighBytes = 20 * Gibibyte;

    /// <summary>Sous ce reste, Windows n'a plus la place d'installer ses mises à jour, quelle que soit la taille du disque.</summary>
    public const long SystemFreeAlwaysHighBytes = 5 * Gibibyte;

    public const double SystemFreeMedium = 0.15;

    public const long SystemFreeMediumBytes = 40 * Gibibyte;

    public const long SystemFreeAlwaysMediumBytes = 10 * Gibibyte;

    // --- Autres disques ---

    /// <summary>Les petites partitions (récupération, constructeur) sont normalement pleines.</summary>
    public const long OtherVolumeMinimumBytes = 16 * Gibibyte;

    public const double OtherVolumeFree = 0.05;

    public const long OtherVolumeFreeBytes = 10 * Gibibyte;

    // --- Processeur ---

    /// <summary>Seule faiblesse démontrable sans tableau de référence : deux cœurs logiques ou moins.</summary>
    public const int WeakCpuLogicalCores = 2;

    public const double WeakCpuBusyLoad = 0.70;

    /// <summary>Part du processeur total prise par un seul programme. La mesure est courte, donc impact faible.</summary>
    public const double BusyProgramLow = 0.30;

    public const double BusyProgramMedium = 0.60;

    // --- Températures en °C. Hors de l'intervalle plausible, le capteur est considéré comme muet.

    public const int PlausibleTemperatureMin = 1;

    public const int PlausibleTemperatureMax = 125;

    /// <summary>Un processeur récent atteint normalement 90 °C sur un pic : on n'alerte qu'au-dessus.</summary>
    public const int CpuHot = 95;

    public const int CpuVeryHot = 100;

    /// <summary>Un SSD NVMe se bride vers 80 à 85 °C.</summary>
    public const int NvmeHot = 75;

    public const int NvmeVeryHot = 85;

    /// <summary>Les SSD SATA sont généralement garantis jusqu'à 70 °C.</summary>
    public const int SataHot = 65;

    public const int SataVeryHot = 72;

    /// <summary>Les disques durs sont généralement garantis jusqu'à 60 °C.</summary>
    public const int HddHot = 55;

    public const int HddVeryHot = 62;

    // --- Démarrage et système ---

    public const int StartupEntriesMedium = 10;

    public const int StartupEntriesHigh = 20;

    public static TimeSpan LongUptime { get; } = TimeSpan.FromDays(14);

    public static TimeSpan VeryLongUptime { get; } = TimeSpan.FromDays(30);

    /// <summary>Microsoft a cessé de publier les mises à jour gratuites de Windows 10 le 14 octobre 2025.</summary>
    public static DateTimeOffset Windows10EndOfSupport { get; } = new(2025, 10, 14, 0, 0, 0, TimeSpan.Zero);
}
