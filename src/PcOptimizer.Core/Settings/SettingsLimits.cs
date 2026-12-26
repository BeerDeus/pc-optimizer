namespace PcOptimizer.Core.Settings;

/// <summary>Bornes des réglages, partagées par l'écran Paramètres et la lecture du fichier.</summary>
public static class SettingsLimits
{
    public const int MinOldFileMonths = 1;
    public const int MaxOldFileMonths = 120;
    public const int MinLargeFileMegabytes = 10;
    public const int MaxLargeFileMegabytes = 100_000;

    /// <summary>Ramène chaque valeur hors bornes à la borne la plus proche.</summary>
    public static AppSettings Normalize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            Theme = Enum.IsDefined(settings.Theme) ? settings.Theme : AppTheme.System,
            OldFileMonths = Math.Clamp(settings.OldFileMonths, MinOldFileMonths, MaxOldFileMonths),
            LargeFileMegabytes = Math.Clamp(settings.LargeFileMegabytes, MinLargeFileMegabytes, MaxLargeFileMegabytes),
        };
    }
}
