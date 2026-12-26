using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Settings;

namespace PcOptimizer.App.ViewModels;

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class SettingsViewModel : ScreenViewModel
{
    private static readonly int[] Months = [6, 12, 18, 24, 36, 60];
    private static readonly int[] Megabytes = [50, 100, 250, 500, 1024];

    private readonly AppSettingsService _settings;
    private readonly ILocationOpener _opener;
    private readonly ILocalLog _log;

    public SettingsViewModel(AppSettingsService settings, FeatureSet features, ILocationOpener opener, ILocalLog log)
    {
        ArgumentNullException.ThrowIfNull(features);
        _settings = settings;
        _opener = opener;
        _log = log;
        ShowsDiskSpaceSettings = features.Has(ScreenId.DiskSpace);
        ShowsRestorePointSetting = features.Has(ScreenId.Cleanup) || features.Has(ScreenId.Startup);

        // Une valeur modifiée à la main dans le fichier reste proposée au lieu d'être remplacée en silence.
        OldFileChoices = [.. Months.Append(settings.Current.OldFileMonths).Where(m => m is >= SettingsLimits.MinOldFileMonths and <= SettingsLimits.MaxOldFileMonths).Distinct().Order().Select(m => new Choice<int>(m, MonthsLabel(m)))];
        LargeFileChoices = [.. Megabytes.Append(settings.Current.LargeFileMegabytes).Where(m => m is >= SettingsLimits.MinLargeFileMegabytes and <= SettingsLimits.MaxLargeFileMegabytes).Distinct().Order().Select(m => new Choice<int>(m, Format.Size(m * 1024L * 1024)))];
    }

    public override string Title => "Paramètres";

    public override string Description => "Vos choix sont enregistrés tout de suite, sur ce PC.";

    public bool IsSystemTheme
    {
        get => _settings.Current.Theme == AppTheme.System;
        set => SetTheme(value, AppTheme.System);
    }

    public bool IsLightTheme
    {
        get => _settings.Current.Theme == AppTheme.Light;
        set => SetTheme(value, AppTheme.Light);
    }

    public bool IsDarkTheme
    {
        get => _settings.Current.Theme == AppTheme.Dark;
        set => SetTheme(value, AppTheme.Dark);
    }

    public bool ReduceMotion
    {
        get => _settings.Current.ReduceMotion;
        set => Update(s => s with { ReduceMotion = value });
    }

    public bool RestorePointByDefault
    {
        get => _settings.Current.RestorePointByDefault;
        set => Update(s => s with { RestorePointByDefault = value });
    }

    public bool ShowsDiskSpaceSettings { get; }

    public bool ShowsRestorePointSetting { get; }

    public IReadOnlyList<Choice<int>> OldFileChoices { get; }

    public IReadOnlyList<Choice<int>> LargeFileChoices { get; }

    public Choice<int>? OldFile
    {
        get => OldFileChoices.FirstOrDefault(c => c.Value == _settings.Current.OldFileMonths);
        set
        {
            if (value is not null)
            {
                Update(s => s with { OldFileMonths = value.Value });
            }
        }
    }

    public Choice<int>? LargeFile
    {
        get => LargeFileChoices.FirstOrDefault(c => c.Value == _settings.Current.LargeFileMegabytes);
        set
        {
            if (value is not null)
            {
                Update(s => s with { LargeFileMegabytes = value.Value });
            }
        }
    }

    public string LogDirectory => _log.DirectoryPath;

    public string VersionText { get; } =
        "Version " + (typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "inconnue");

    [RelayCommand]
    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            _opener.OpenFolder(LogDirectory);
        }
        catch (Exception e)
        {
            _log.Error("Ouverture du dossier des journaux", e);
            ShowNotice(NoticeKind.Warning, $"Le dossier n'a pas pu être ouvert. Il se trouve ici : {LogDirectory}");
        }
    }

    internal static string MonthsLabel(int months) => months switch
    {
        12 => "1 an",
        > 12 when months % 12 == 0 => $"{months / 12} ans",
        _ => $"{months} mois",
    };

    private void SetTheme(bool selected, AppTheme theme)
    {
        if (selected)
        {
            Update(s => s with { Theme = theme });
        }
    }

    private void Update(Func<AppSettings, AppSettings> change)
    {
        var saved = _settings.Update(change);
        OnPropertyChanged(string.Empty);
        if (saved)
        {
            Notice = null;
        }
        else
        {
            ShowNotice(NoticeKind.Warning, "Vos choix s'appliquent, mais n'ont pas pu être enregistrés : ils seront perdus à la fermeture.");
        }
    }
}
