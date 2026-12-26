using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.ViewModels;

/// <summary>Couleur et icône d'une pastille. Le texte, lui, est toujours présent.</summary>
public enum BadgeTone
{
    Neutral,
    Good,
    Information,
    Attention,
    Danger,
}

/// <summary>Mots de l'interface pour les données du diagnostic (vocabulaire de docs/DESIGN.md).</summary>
public static class DiagnosticTexts
{
    public const string Unknown = "Inconnu";

    /// <summary>« inconnu » dans une phrase, « Inconnu » seul dans une colonne.</summary>
    public static string Standalone(string value) =>
        string.Equals(value, Format.Unknown, StringComparison.Ordinal) ? Unknown : value;

    public static string Media(MediaKind media) => media switch
    {
        MediaKind.Ssd => "SSD (rapide)",
        MediaKind.Hdd => "Disque dur classique (lent)",
        _ => "Type inconnu",
    };

    public static string? Bus(BusKind bus) => bus switch
    {
        BusKind.Sata => "SATA",
        BusKind.Nvme => "NVMe",
        BusKind.Usb => "branché en USB",
        BusKind.Sd => "carte SD",
        BusKind.Raid => "RAID",
        BusKind.Virtual => "disque virtuel",
        _ => null,
    };

    public static (string Text, BadgeTone Tone) Health(HealthState state) => state switch
    {
        HealthState.Healthy => ("Bon état", BadgeTone.Good),
        HealthState.Warning => ("À surveiller", BadgeTone.Attention),
        HealthState.Unhealthy => ("Panne annoncée", BadgeTone.Danger),
        _ => ("État inconnu", BadgeTone.Neutral),
    };

    public static string Letters(IReadOnlyList<string> letters) => letters.Count switch
    {
        0 => "Aucun disque visible dans Windows",
        1 => $"Contient {letters[0]}",
        _ => $"Contient {string.Join(", ", letters.Take(letters.Count - 1))} et {letters[^1]}",
    };

    public static string Plural(long count, string singular, string plural) =>
        $"{Format.Count(count)}\u00A0{(count >= 2 ? plural : singular)}";

    /// <summary>
    /// Même message partout où un disque annonce une panne : quoi faire, concrètement et dans l'ordre. <c>null</c> si aucun.
    /// </summary>
    public static NoticeViewModel? DiskFailureNotice(IEnumerable<PhysicalDisk> disks)
    {
        var failing = disks.Where(d => d.Health.State == HealthState.Unhealthy).ToList();
        if (failing.Count == 0)
        {
            return null;
        }

        var letters = failing.SelectMany(d => d.DriveLetters).ToList();
        var subject = letters.Count == 0 ? "Un disque de ce PC annonce une panne."
            : $"Le disque qui {Letters(letters).Replace("Contient", "contient", StringComparison.Ordinal)} annonce une panne. Il peut s'arrêter à tout moment.";
        return new NoticeViewModel(NoticeKind.Blocking, subject + " Mettez d'abord vos fichiers à l'abri :")
        {
            Steps =
            [
                "Branchez un disque externe ou une clé USB assez grande.",
                "Copiez-y ce que vous ne pourriez pas retrouver : photos, documents, travaux.",
                "Faites ensuite remplacer ce disque. Aucun logiciel, y compris celui-ci, ne peut le réparer.",
            ],
        };
    }
}
