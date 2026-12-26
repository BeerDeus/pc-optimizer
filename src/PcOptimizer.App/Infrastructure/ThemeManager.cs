using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using PcOptimizer.App.Controls;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Settings;

namespace PcOptimizer.App.Infrastructure;

public enum EffectiveTheme
{
    Light,
    Dark,
    HighContrast,
}

/// <summary>Applique le thème à chaud et suit Windows : clair ou sombre, contraste élevé, animations.</summary>
public sealed class ThemeManager : IDisposable
{
    private readonly Application _application;
    private readonly AppSettingsService _settings;
    private readonly ISystemAppearance _appearance;
    private bool _followsWindows;

    public ThemeManager(Application application, AppSettingsService settings, ISystemAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(settings);
        _application = application;
        _settings = settings;
        _appearance = appearance;
        _settings.Changed += OnSettingsChanged;
        Apply();
    }

    public EffectiveTheme Current { get; private set; }

    public static EffectiveTheme Resolve(AppTheme choice, bool? windowsUsesLight, bool highContrast) => (highContrast, choice) switch
    {
        (true, _) => EffectiveTheme.HighContrast,
        (_, AppTheme.Light) => EffectiveTheme.Light,
        (_, AppTheme.Dark) => EffectiveTheme.Dark,
        _ => windowsUsesLight == false ? EffectiveTheme.Dark : EffectiveTheme.Light,
    };

    public static ResourceDictionary Load(EffectiveTheme theme) => new()
    {
        Source = new Uri($"/PCOptimizer;component/Themes/{theme}.xaml", UriKind.Relative),
    };

    public void FollowWindows()
    {
        if (!_followsWindows)
        {
            _followsWindows = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    /// <summary>Accorde la barre de titre d'une fenêtre, maintenant et à chaque changement de thème.</summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (new WindowInteropHelper(window).Handle != 0)
        {
            ApplyTitleBar(window);
        }
        else
        {
            window.SourceInitialized += (_, _) => ApplyTitleBar(window);
        }
    }

    public void Apply()
    {
        Current = Resolve(_settings.Current.Theme, _appearance.AppsUseLightTheme, SystemParameters.HighContrast);
        Motion.IsReduced = _settings.Current.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        ApplyDictionary(_application, Current);
        foreach (Window window in _application.Windows)
        {
            ApplyTitleBar(window);
        }
    }

    /// <summary>Le dictionnaire du thème est toujours le premier (voir App.xaml).</summary>
    public static void ApplyDictionary(Application application, EffectiveTheme theme)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.Resources.MergedDictionaries[0] = Load(theme);
    }

    public void Dispose()
    {
        // Événement statique : sans ce retrait, il garderait la fenêtre en mémoire.
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _settings.Changed -= OnSettingsChanged;
    }

    private void ApplyTitleBar(Window window) =>
        _appearance.SetTitleBarTheme(new WindowInteropHelper(window).Handle, Current == EffectiveTheme.Dark);

    private void OnSettingsChanged(object? sender, EventArgs e) => Apply();

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility)
        {
            // Après la mise à jour de SystemParameters, que WPF fait en traitant le même message.
            _application.Dispatcher.BeginInvoke(Apply, DispatcherPriority.Background);
        }
    }
}
