namespace PcOptimizer.Core.Desktop;

/// <summary>Apparence de Windows, lue et appliquée sans que l'interface appelle le système elle-même.</summary>
public interface ISystemAppearance
{
    /// <summary>Choix « clair / sombre » des applications dans Windows ; <c>null</c> si illisible.</summary>
    bool? AppsUseLightTheme { get; }

    /// <summary>Accorde la barre de titre au thème. Sans effet sur les versions de Windows qui ne le permettent pas.</summary>
    void SetTitleBarTheme(nint window, bool dark);
}

/// <summary>Ouvre l'Explorateur de fichiers. Ne modifie rien.</summary>
public interface ILocationOpener
{
    void OpenFolder(string directory);

    /// <summary>Ouvre le dossier parent avec l'élément sélectionné.</summary>
    void ShowInFolder(string path);
}
