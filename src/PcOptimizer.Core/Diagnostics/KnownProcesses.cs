namespace PcOptimizer.Core.Diagnostics;

/// <summary>
/// Processus que l'on ne doit jamais conseiller de fermer : Windows, sa sécurité, et PC Optimizer lui-même.
/// </summary>
internal static class KnownProcesses
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        // Le « processus inactif » représente le temps libre, pas une charge.
        "Idle", "System Idle Process", "Processus inactif du système", "PcOptimizer", "PC Optimizer", "PcOptimizer.App",
    };

    private static readonly HashSet<string> Windows = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Secure System", "Memory Compression", "MemCompression", "smss", "csrss", "wininit",
        "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost", "dwm", "explorer", "sihost", "taskhostw",
        "RuntimeBroker", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "ctfmon",
        "conhost", "dllhost", "spoolsv", "audiodg", "WmiPrvSE", "ApplicationFrameHost", "TextInputHost", "vmmem",
        "vmmemWSL", "SecurityHealthService", "SecurityHealthSystray", "NisSrv", "WUDFHost", "Taskmgr",
    };

    /// <summary>Travaux de fond de Windows qui se terminent seuls, avec une explication simple.</summary>
    private static readonly Dictionary<string, string> Background = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng"] = "l'antivirus de Windows vérifie des fichiers",
        ["MpDefenderCoreService"] = "l'antivirus de Windows vérifie des fichiers",
        ["TiWorker"] = "Windows installe ou prépare une mise à jour",
        ["TrustedInstaller"] = "Windows installe ou prépare une mise à jour",
        ["MoUsoCoreWorker"] = "Windows cherche des mises à jour",
        ["wuauclt"] = "Windows cherche des mises à jour",
        ["SearchIndexer"] = "Windows met à jour son index de recherche",
        ["SearchProtocolHost"] = "Windows met à jour son index de recherche",
        ["CompatTelRunner"] = "Windows vérifie la compatibilité de vos programmes",
        ["Defrag"] = "Windows optimise vos disques",
    };

    public static bool IsIgnored(ProcessUsage process) => Ignored.Contains(process.Name);

    public static string? BackgroundWork(ProcessUsage process) => Background.GetValueOrDefault(process.Name);

    /// <summary>Vrai s'il s'agit d'un programme que l'utilisateur peut raisonnablement fermer.</summary>
    public static bool IsClosable(ProcessUsage process) =>
        !IsIgnored(process) && !Windows.Contains(process.Name) && !Background.ContainsKey(process.Name);

    public static string DisplayName(ProcessUsage process) =>
        string.IsNullOrWhiteSpace(process.DisplayName) ? process.Name : process.DisplayName.Trim();
}
