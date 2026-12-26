using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.Shell;

/// <summary>Ordre de la navigation. Le raccourci Ctrl+N d'un écran est sa position, même si un autre écran est masqué.</summary>
public enum ScreenId
{
    Home = 1,
    Diagnostic,
    DiskSpace,
    Cleanup,
    Move,
    Startup,
    History,
    Settings,
}

/// <param name="Icon">Clé dans Themes/Icons.xaml, sans le préfixe « Icon. ».</param>
/// <param name="OpenLabel">Libellé d'un bouton qui mène à cet écran.</param>
public sealed record ScreenInfo(ScreenId Id, string Title, string Icon, string OpenLabel)
{
    public string Shortcut => $"Ctrl+{(int)Id}";

    public string ToolTip => $"{Title} ({Shortcut})";
}

public static class ScreenCatalog
{
    public static IReadOnlyList<ScreenInfo> All { get; } =
    [
        new(ScreenId.Home, "Accueil", "Home", "Revenir à l'accueil"),
        new(ScreenId.Diagnostic, "Diagnostic", "Diagnostic", "Voir le diagnostic"),
        new(ScreenId.DiskSpace, "Espace disque", "DiskSpace", "Voir l'espace disque"),
        new(ScreenId.Cleanup, "Nettoyage", "Cleanup", "Ouvrir le nettoyage"),
        new(ScreenId.Move, "Déplacement", "Move", "Ouvrir le déplacement"),
        new(ScreenId.Startup, "Démarrage", "Startup", "Gérer le démarrage"),
        new(ScreenId.History, "Historique", "History", "Voir l'historique"),
        new(ScreenId.Settings, "Paramètres", "Settings", "Ouvrir les paramètres"),
    ];

    public static ScreenInfo Get(ScreenId id) => All.First(s => s.Id == id);

    public static ScreenId? FromSuggestion(SuggestedScreen screen) => screen switch
    {
        SuggestedScreen.Diagnostic => ScreenId.Diagnostic,
        SuggestedScreen.DiskSpace => ScreenId.DiskSpace,
        SuggestedScreen.Cleanup => ScreenId.Cleanup,
        SuggestedScreen.Move => ScreenId.Move,
        SuggestedScreen.Startup => ScreenId.Startup,
        _ => null,
    };
}

/// <summary>Écrans livrés. Un écran absent n'apparaît nulle part : ni navigation, ni raccourci, ni bouton.</summary>
public sealed class FeatureSet(params IReadOnlyList<ScreenId> screens)
{
    /// <summary>À compléter à chaque écran livré.</summary>
    public static FeatureSet Delivered { get; } = new(ScreenId.Home, ScreenId.Diagnostic, ScreenId.DiskSpace, ScreenId.Cleanup, ScreenId.Move, ScreenId.Settings);

    public IReadOnlyList<ScreenInfo> Screens { get; } = [.. ScreenCatalog.All.Where(s => screens.Contains(s.Id))];

    public bool Has(ScreenId id) => Screens.Any(s => s.Id == id);
}

public interface INavigationService
{
    bool CanNavigate(ScreenId id);

    /// <summary>Sans effet si l'écran n'est pas livré ou si un récapitulatif est ouvert.</summary>
    void Navigate(ScreenId id);
}
