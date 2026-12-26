namespace PcOptimizer.Core.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>Réduit les animations même si Windows les autorise.</summary>
    public bool ReduceMotion { get; init; }

    /// <summary>Un fichier non modifié depuis ce nombre de mois est « ancien ».</summary>
    public int OldFileMonths { get; init; } = 12;

    /// <summary>Taille minimale d'un « gros fichier », en Mo.</summary>
    public int LargeFileMegabytes { get; init; } = 100;

    /// <summary>Coche « Créer un point de restauration » d'office avant les actions système.</summary>
    public bool RestorePointByDefault { get; init; } = true;
}

public interface ISettingsStore
{
    /// <summary>Réglages par défaut si le fichier est absent ou abîmé.</summary>
    AppSettings Load();

    void Save(AppSettings settings);
}
