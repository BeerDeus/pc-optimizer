namespace PcOptimizer.Core.Moving;

/// <summary>Mode d'emploi du déplacement par le launcher : l'application ne déplace jamais un jeu elle-même.</summary>
public static class GameMoveGuide
{
    public static string LauncherName(GameLauncher launcher) => launcher switch
    {
        GameLauncher.Steam => "Steam",
        GameLauncher.Epic => "Epic Games Launcher",
        _ => throw new ArgumentOutOfRangeException(nameof(launcher)),
    };

    public static string Sentence(GameLauncher launcher) =>
        $"Déplacez-le depuis {LauncherName(launcher)}, sinon il ne le retrouverait plus.";

    public static IReadOnlyList<string> Steps(GameLauncher launcher) => launcher switch
    {
        GameLauncher.Steam =>
        [
            "Fermez le jeu, puis ouvrez Steam.",
            "Menu Steam > Paramètres > Stockage. Si le disque voulu n'est pas dans la liste, ajoutez-le.",
            "Dans la bibliothèque, faites un clic droit sur le jeu > Propriétés > Fichiers installés.",
            "Cliquez sur « Déplacer le dossier d'installation », choisissez le disque et attendez la fin.",
        ],
        GameLauncher.Epic =>
        [
            "Fermez le jeu, puis ouvrez Epic Games Launcher.",
            "Dans la bibliothèque, cliquez sur les trois points du jeu, puis sur « Gérer ».",
            "À la ligne « Installation », choisissez de déplacer le jeu, puis sélectionnez un dossier sur l'autre disque.",
            "Attendez la fin avant de lancer le jeu. Si cette option n'apparaît pas, mettez Epic Games Launcher à jour.",
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(launcher)),
    };
}
