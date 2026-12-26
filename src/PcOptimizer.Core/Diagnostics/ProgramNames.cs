namespace PcOptimizer.Core.Diagnostics;

/// <summary>
/// Noms simples des programmes de Windows : « Antimalware Service Executable » inquiète et n'apprend rien,
/// « Antivirus de Windows » suffit.
/// </summary>
public static class ProgramNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng"] = "Antivirus de Windows",
        ["MpDefenderCoreService"] = "Antivirus de Windows",
        ["NisSrv"] = "Antivirus de Windows (réseau)",
        ["SecurityHealthService"] = "Sécurité Windows",
        ["SecurityHealthSystray"] = "Sécurité Windows",
        ["svchost"] = "Services de Windows",
        ["services"] = "Services de Windows",
        ["System"] = "Windows",
        ["Registry"] = "Windows (registre)",
        ["Memory Compression"] = "Windows (mémoire compressée)",
        ["MemCompression"] = "Windows (mémoire compressée)",
        ["dwm"] = "Affichage des fenêtres de Windows",
        ["explorer"] = "Bureau et Explorateur de fichiers",
        ["TiWorker"] = "Installation des mises à jour de Windows",
        ["TrustedInstaller"] = "Installation des mises à jour de Windows",
        ["MoUsoCoreWorker"] = "Recherche de mises à jour de Windows",
        ["wuauclt"] = "Recherche de mises à jour de Windows",
        ["SearchIndexer"] = "Recherche de Windows",
        ["SearchProtocolHost"] = "Recherche de Windows",
        ["SearchHost"] = "Recherche de Windows",
        ["CompatTelRunner"] = "Vérification de compatibilité de Windows",
        ["spoolsv"] = "Impression",
        ["audiodg"] = "Son de Windows",
        ["RuntimeBroker"] = "Autorisations des applications de Windows",
        ["WmiPrvSE"] = "Service d'informations de Windows",
    };

    /// <summary>Nom simple d'un programme de Windows à partir du nom de son fichier, sinon <c>null</c>.</summary>
    public static string? Find(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = fileName.Trim();
        return Known.GetValueOrDefault(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
    }

    public static string Display(ProcessUsage process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return Find(process.Name) ?? KnownProcesses.DisplayName(process);
    }
}
