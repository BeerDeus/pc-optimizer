using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Core.Moving;

/// <summary>Règles du moteur que les tests doivent pouvoir assouplir. L'application utilise toujours les valeurs par défaut.</summary>
public sealed record MovePolicy
{
    public static MovePolicy Default { get; } = new();

    /// <summary>Tests seulement : un déplacement sur le même disque ne libère rien.</summary>
    internal bool AllowSameVolume { get; init; }

    /// <summary>Tests seulement : un runner peut n'avoir qu'un disque virtuel sans informations.</summary>
    internal bool IgnoreFileSystem { get; init; }
}

/// <summary>Avertissements et interdictions sur un disque cible.</summary>
internal static class MoveTargetAssessor
{
    public const string UnhealthySource =
        "Le disque qui contient ces fichiers signale une panne. Ne déplacez rien : sauvegardez d'abord vos fichiers importants sur un autre support.";

    public const string UnhealthyTarget =
        "Ce disque signale une panne : vos fichiers n'y seraient pas en sécurité. Sauvegardez ce qu'il contient et remplacez-le.";

    /// <param name="snapshot">Disques et volumes actuels.</param>
    /// <param name="source">Volume d'origine, <c>null</c> si inconnu.</param>
    /// <param name="target">Volume cible.</param>
    /// <param name="kind">Dossier Windows ou élément choisi ; <c>null</c> si ce n'est pas encore décidé.</param>
    /// <param name="policy">Règles en vigueur.</param>
    public static List<TargetNotice> Assess(
        StorageSnapshot snapshot, VolumeInfo? source, VolumeInfo target, MoveKind? kind, MovePolicy policy)
    {
        var notices = new List<TargetNotice>();
        if (source is not null && string.Equals(source.Root, target.Root, StringComparison.OrdinalIgnoreCase) && !policy.AllowSameVolume)
        {
            Block("C'est déjà le disque de ces fichiers : les déplacer ne libérerait aucun espace.");
        }

        AssessFormat(notices, target, policy);
        switch (snapshot.HealthOf(target))
        {
            case HealthState.Unhealthy:
                Block(UnhealthyTarget);
                break;
            case HealthState.Warning:
                Warn("Ce disque montre des signes d'usure. Gardez une sauvegarde de ces fichiers ailleurs.");
                break;
            case HealthState.Unknown:
                Warn("L'état de santé de ce disque est inconnu. Gardez une sauvegarde de vos fichiers importants.");
                break;
            default:
                break;
        }

        var disks = snapshot.Disks.Where(d => target.DiskNumbers.Contains(d.Number)).ToList();
        if (source is not null && !string.Equals(source.Root, target.Root, StringComparison.OrdinalIgnoreCase)
            && source.DiskNumbers.Intersect(target.DiskNumbers).Any())
        {
            Warn($"Ce disque et {source.Root[..2]} sont sur le même disque physique : cela libère {source.Root[..2]}, mais ne protège pas vos fichiers d'une panne et n'accélère rien.");
        }

        if (disks.Exists(d => d.Media == MediaKind.Hdd))
        {
            Warn("Disque dur classique (lent) : ces fichiers s'ouvriront plus lentement que depuis un SSD.");
        }

        if (IsRemovable(target, disks))
        {
            if (kind == MoveKind.KnownFolder)
            {
                // Débranché, Windows ne trouverait plus Bureau ou Documents : session dégradée et programmes qui
                // enregistrent ailleurs sans prévenir.
                Block("Ce disque peut être débranché. Windows a besoin de ses dossiers en permanence : choisissez un disque interne.");
            }
            else
            {
                Warn("Ce disque peut être débranché : ces fichiers seront inaccessibles sans lui. S'il est perdu ou tombe en panne, ils le sont aussi. Gardez une sauvegarde.");
            }
        }

        return notices;

        void Block(string message) => notices.Add(new(TargetNoticeLevel.Blocking, message));
        void Warn(string message) => notices.Add(new(TargetNoticeLevel.Warning, message));
    }

    /// <summary>Le plus grand de 1 Go et 5 % : de quoi absorber dossiers, droits et petits fichiers ajoutés en route.</summary>
    public static long Margin(long bytes) => Math.Max(1024L * 1024 * 1024, bytes / 20);

    public static TargetNotice? AssessSpace(long needed, long? free) => free switch
    {
        null => new(TargetNoticeLevel.Blocking, "L'espace libre de ce disque n'a pas pu être lu."),
        { } value when value < needed => new(
            TargetNoticeLevel.Blocking,
            $"Pas assez de place : il faut {Format.Size(needed)} (marge de sécurité comprise), il reste {Format.Size(value)}."),
        _ => null,
    };

    private static void AssessFormat(List<TargetNotice> notices, VolumeInfo target, MovePolicy policy)
    {
        switch (target.Kind)
        {
            case VolumeKind.Network:
                notices.Add(new(TargetNoticeLevel.Blocking, "Emplacement réseau : la copie ne pourrait pas être vérifiée de façon fiable."));
                return;
            case VolumeKind.Optical or VolumeKind.Ram:
                notices.Add(new(TargetNoticeLevel.Blocking, "Ce type de disque ne peut pas accueillir vos fichiers durablement."));
                return;
            default:
                break;
        }

        if (!policy.IgnoreFileSystem && target.FileSystem?.ToUpperInvariant() is not ("NTFS" or "REFS"))
        {
            notices.Add(new(
                TargetNoticeLevel.Blocking,
                $"Format {Format.Text(target.FileSystem)} : il ne conserve pas tous les droits et informations de vos fichiers. Il faut un disque au format NTFS ou ReFS."));
        }
    }

    private static bool IsRemovable(VolumeInfo target, List<PhysicalDisk> disks) =>
        target.Kind == VolumeKind.Removable || disks.Exists(d => d.IsRemovable == true || d.Bus is BusKind.Usb or BusKind.Sd);
}
