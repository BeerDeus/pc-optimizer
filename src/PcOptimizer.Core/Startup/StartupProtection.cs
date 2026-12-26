using System.Text.RegularExpressions;

namespace PcOptimizer.Core.Startup;

/// <summary>
/// Entrées à ne pas modifier, ou à ne modifier qu'en connaissance de cause.
/// <list type="bullet">
/// <item><b>Protégé</b> : sécurité de Windows et antivirus. Les désactiver expose le PC sans que rien ne se voie,
/// et leur propre réglage est le bon endroit pour le faire.</item>
/// <item><b>Averti seulement</b> : utilitaires son, graphique, pavé tactile et clavier. Le pilote lui-même n'est pas
/// lancé d'ici : on perd au pire des gestes, des raccourcis ou un panneau de réglages, et c'est réversible.
/// Les bloquer empêcherait d'alléger un démarrage où ils sont souvent inutiles.</item>
/// </list>
/// Dans le doute sur un antivirus, on protège : une entrée grisée à tort coûte moins qu'un PC sans protection.
/// </summary>
public static partial class StartupProtection
{
    public const string WindowsSecurityReason =
        "C'est la sécurité de Windows. Elle doit rester active pour vous prévenir en cas de menace.";

    public const string AntivirusReason =
        "C'est votre antivirus. S'il ne se lance pas, le PC n'est plus protégé. Pour le régler, passez par ses propres paramètres.";

    private static readonly HashSet<string> WindowsSecurityFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealthSystray", "SecurityHealthHost", "SecurityHealthService", "MSASCui", "MSASCuiL", "MpCmdRun", "MsMpEng",
    };

    private static readonly HashSet<string> WindowsSecurityNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth", "SecurityHealthSystray", "WindowsDefender", "Windows Defender", "Windows Security", "Sécurité Windows",
        "Windows Security notification icon",
    };

    private static readonly HashSet<string> AntivirusFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "AvastUI", "AvLaunch", "AVGUI", "avgnt", "Avira.Systray", "Avira.Spotlight.UI.Application.Messaging", "bdagent", "bdntwrk", "seccenter",
        "egui", "eguiProxy", "ecmds", "avp", "avpui", "ksde", "ksdeui", "mcuicnt", "mcagent", "NortonSecurity",
        "NortonUI", "nsWscSvc", "ccSvcHst", "mbam", "mbamtray", "PSUAMain", "PSUAService", "uiSeAgnt", "PtSessionAgent",
        "Sophos UI", "SophosUI", "fshoster32", "fshoster64", "fs_ui_32", "AVKTray", "GDFirewallTray", "WRSA", "cis", "cistray",
        "SentinelAgent", "SentinelUI", "CSFalconService", "CSFalconContainer", "360Tray", "QHSafeTray", "drweb32w", "spideragent",
    };

    public static StartupEntry Apply(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.ProtectedReason is null && FindReason(entry) is { } reason ? entry with { ProtectedReason = reason } : entry;
    }

    /// <summary>Raison de ne pas toucher à l'entrée, ou <c>null</c>.</summary>
    public static string? FindReason(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var file = FileName(entry);
        var name = entry.Name.Trim();
        if (WindowsSecurityNames.Contains(name) || (file is not null && WindowsSecurityFiles.Contains(file)))
        {
            return WindowsSecurityReason;
        }

        // Certains antivirus nomment leur entrée comme leur fichier (« AvastUI.exe »).
        return (file is not null && AntivirusFiles.Contains(file))
            || AntivirusFiles.Contains(WithoutExtension(name))
            || AntivirusPattern().IsMatch(name)
            || (entry.Publisher is not null && AntivirusPattern().IsMatch(entry.Publisher))
            ? AntivirusReason
            : null;
    }

    /// <summary>Conséquence à lire avant de désactiver l'entrée, ou <c>null</c>.</summary>
    public static string? FindWarning(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = string.Join(' ', entry.Name, entry.Publisher, FileName(entry));
        if (TouchpadPattern().IsMatch(text))
        {
            return "Ce programme accompagne le pavé tactile ou le clavier : sans lui, certains gestes ou touches spéciales peuvent ne plus fonctionner.";
        }

        if (AudioPattern().IsMatch(text))
        {
            return "Ce programme accompagne le son : le son continuera de fonctionner, mais certains réglages ou la détection du casque peuvent manquer.";
        }

        return GraphicsPattern().IsMatch(text)
            ? "Ce programme accompagne la carte graphique : l'affichage continuera de fonctionner, mais ses raccourcis et réglages ne seront plus disponibles d'office."
            : null;
    }

    /// <summary>Nom du programme sans extension, depuis son emplacement ou, à défaut, sa ligne de commande.</summary>
    internal static string? FileName(StartupEntry entry)
    {
        var path = entry.ExecutablePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var match = CommandPattern().Match(entry.Command ?? string.Empty);
            path = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value;
        }

        // Découpe manuelle : sous Linux (tests), Path ne connaît pas la barre inverse.
        var name = WithoutExtension(path[(path.LastIndexOfAny(['\\', '/']) + 1)..].Trim());
        return name.Length == 0 ? null : name;
    }

    private static string WithoutExtension(string file) =>
        file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;

    // Mots entiers : « ESET » ne doit pas reconnaître « Reset ».
    [GeneratedRegex(
        @"\b(avast|avg|avira|bitdefender|eset|kaspersky|mcafee|norton|symantec|nortonlifelock|gen digital|malwarebytes|sophos"
        + @"|trend micro|panda security|watchguard|f-secure|withsecure|g ?data|webroot|comodo|crowdstrike|sentinelone|dr\.? ?web"
        + @"|qihoo|emsisoft|k7 computing|zonealarm|check point|cylance|carbon black|antivirus|anti-virus)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AntivirusPattern();

    [GeneratedRegex(
        @"synaptics|\bsyntp\w*|\belan\b|\betdctrl\w*|\bapoint\w*|\balps\b|touchpad|trackpad|precision ?touch|\bhotkey\w*|\bfn ?key\w*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TouchpadPattern();

    [GeneratedRegex(
        @"realtek|\brthdvcpl\b|\brtkaud\w*|\bravcpl64\b|\bravbg64\b|\bwavesmaxx\w*|\bwaves\b|\bwavessvc\w*|nahimic|dolby|\bdts\b|conexant|sonic ?studio|\baudio\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AudioPattern();

    [GeneratedRegex(
        @"nvidia|\bnvbackend\b|\bnvcontainer\b|\bradeon\w*|advanced micro devices|\bamd\w*|\bigfx\w*|\bintel\b.*\bgraphics\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GraphicsPattern();

    [GeneratedRegex("""^\s*(?:"(?<quoted>[^"]+)"|(?<bare>.+?\.exe)(?=\s|$|,)|(?<bare>\S+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();
}
