namespace PcOptimizer.Core.Diagnostics.Collecting;

/// <summary>Nomme en langage simple ce qui n'a pas pu être lu.</summary>
public static class UnavailableReadings
{
    public const string CpuTemperature = "Température du processeur";
    public const string Storage = "Disques";
    public const string Startup = "Programmes au démarrage";

    /// <summary>Sources en échec, puis données manquantes constatées dans la photographie.</summary>
    public static IReadOnlyList<string> Describe(DiagnosticSnapshot snapshot, IEnumerable<string> failedSources)
    {
        var labels = new List<string>(failedSources);
        if (snapshot.Disks.Count == 0)
        {
            labels.Add(Storage);
        }

        if (snapshot.StartupEntries is null)
        {
            labels.Add(Startup);
        }

        if (snapshot.Os.IsLaptop is null)
        {
            labels.Add("Type d'ordinateur (portable ou fixe)");
        }

        labels.AddRange(
            from volume in snapshot.Volumes
            where volume.TotalBytes is null && (volume.Kind is VolumeKind.Fixed or VolumeKind.Network)
            select $"Contenu du disque {volume.Root.TrimEnd('\\')} (pas de réponse)");
        labels.AddRange(snapshot.Disks.Where(d => d.Health.State == HealthState.Unknown).Select(HealthOf));
        if (snapshot.Cpu.TemperatureCelsius is null)
        {
            labels.Add(CpuTemperature);
        }

        return [.. labels.Distinct()];
    }

    /// <summary>Retire de la liste ce qu'une lecture complémentaire a permis de connaître.</summary>
    public static IReadOnlyList<string> Refresh(DiagnosticSnapshot before, DiagnosticSnapshot after)
    {
        var known = after.Disks.Where(d => d.Health.State != HealthState.Unknown).Select(HealthOf).ToHashSet();
        if (after.Cpu.TemperatureCelsius is not null)
        {
            known.Add(CpuTemperature);
        }

        return [.. before.Unavailable.Where(label => !known.Contains(label))];
    }

    // Le numéro distingue deux disques du même modèle.
    private static string HealthOf(PhysicalDisk disk) =>
        disk.Model is { } model ? $"État de santé du disque {disk.Number} ({model})" : $"État de santé du disque {disk.Number}";
}
