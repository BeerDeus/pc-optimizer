using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.Core.Diagnostics;

/// <summary>Libellés français des énumérations, partagés par les rapports et l'interface.</summary>
public static class ReportLabels
{
    public static string Impact(Impact impact) => impact switch
    {
        Diagnostics.Impact.Critical => "Urgent",
        Diagnostics.Impact.High => "Impact fort",
        Diagnostics.Impact.Medium => "Impact moyen",
        Diagnostics.Impact.Low => "Impact faible",
        _ => "Information",
    };

    public static string Kind(FindingKind kind) => kind switch
    {
        FindingKind.Hardware => "Matériel",
        FindingKind.Storage => "Espace disque",
        FindingKind.Software => "Programmes",
        _ => "Windows",
    };

    public static string Health(HealthState state) => state switch
    {
        HealthState.Healthy => "bon",
        HealthState.Warning => "à surveiller",
        HealthState.Unhealthy => "mauvais",
        _ => Format.Unknown,
    };

    public static string Media(MediaKind media) => media switch
    {
        MediaKind.Ssd => "SSD (rapide)",
        MediaKind.Hdd => "Disque dur classique (lent)",
        _ => Format.Unknown,
    };

    public static string Bus(BusKind bus) => bus switch
    {
        BusKind.Sata => "SATA",
        BusKind.Nvme => "NVMe",
        BusKind.Usb => "USB",
        BusKind.Sd => "Carte SD",
        BusKind.Raid => "RAID",
        BusKind.Virtual => "Virtuel",
        BusKind.Other => "Autre",
        _ => Format.Unknown,
    };

    public static string Volume(VolumeKind kind) => kind switch
    {
        VolumeKind.Fixed => "Interne",
        VolumeKind.Removable => "Amovible",
        VolumeKind.Network => "Réseau",
        VolumeKind.Optical => "CD ou DVD",
        VolumeKind.Ram => "En mémoire",
        _ => Format.Unknown,
    };

    public static string Startup(StartupSource source) => source switch
    {
        StartupSource.RegistryUser or StartupSource.FolderUser => "Votre compte",
        StartupSource.RegistryMachine or StartupSource.RegistryMachine32 or StartupSource.FolderMachine => "Tous les comptes du PC",
        StartupSource.PackagedApp => "Application du Microsoft Store",
        StartupSource.ScheduledTask => "Tâche planifiée",
        _ => Format.Unknown,
    };

    public static string Outcome(ActionOutcome outcome) => outcome switch
    {
        ActionOutcome.Succeeded => "Réussi",
        ActionOutcome.Partial => "En partie",
        ActionOutcome.Cancelled => "Annulé",
        _ => "Échec",
    };

    public static string History(HistoryKind kind) => kind switch
    {
        HistoryKind.Cleanup => "Nettoyage",
        HistoryKind.Hibernation => "Mise en veille prolongée",
        HistoryKind.Move => "Déplacement",
        HistoryKind.MoveFinalized => "Déplacement confirmé",
        HistoryKind.MoveRolledBack => "Retour en arrière",
        HistoryKind.StartupChange => "Démarrage",
        HistoryKind.RestorePoint => "Point de restauration",
        _ => "Annulation",
    };

    public static string YesNo(bool? value) => value switch
    {
        true => "Oui",
        false => "Non",
        null => Format.Unknown,
    };
}
