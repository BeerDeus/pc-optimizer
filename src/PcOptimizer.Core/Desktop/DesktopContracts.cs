namespace PcOptimizer.Core.Desktop;

/// <summary>Apparence de Windows, lue et appliquée sans que l'interface appelle le système elle-même.</summary>
public interface ISystemAppearance
{
    /// <summary>Choix « clair / sombre » des applications dans Windows ; <c>null</c> si illisible.</summary>
    bool? AppsUseLightTheme { get; }

    /// <summary>Accorde la barre de titre au thème. Sans effet sur les versions de Windows qui ne le permettent pas.</summary>
    void SetTitleBarTheme(nint window, bool dark);
}

/// <summary>Ouvre un dossier dans l'Explorateur. Ne modifie rien. Pour montrer un élément, voir <see cref="Common.IShellOpener"/>.</summary>
public interface ILocationOpener
{
    void OpenFolder(string directory);
}
