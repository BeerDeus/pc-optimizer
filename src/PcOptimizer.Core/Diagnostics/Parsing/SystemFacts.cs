namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Interprétation des réglages bruts de Windows.</summary>
public static class SystemFacts
{
    private const int FirstWindows11Build = 22000;

    /// <summary>
    /// Nom français de l'édition. Le registre dit encore « Windows 10 » sous Windows 11 : c'est le numéro de build qui tranche.
    /// </summary>
    public static string? WindowsName(string? productName, string? editionId, string? installationType, int? build)
    {
        var isServer = installationType?.StartsWith("Server", StringComparison.OrdinalIgnoreCase)
            ?? productName?.Contains("Server", StringComparison.OrdinalIgnoreCase)
            ?? false;
        if (isServer || build is not { } number || number < 10240)
        {
            return string.IsNullOrWhiteSpace(productName) ? null : productName.Trim();
        }

        var generation = number >= FirstWindows11Build ? "Windows 11" : "Windows 10";
        var edition = editionId?.ToUpperInvariant() switch
        {
            "CORE" or "COREN" or "CORECOUNTRYSPECIFIC" => "Famille",
            "CORESINGLELANGUAGE" => "Famille Unilingue",
            "PROFESSIONAL" or "PROFESSIONALN" => "Professionnel",
            "PROFESSIONALEDUCATION" or "PROFESSIONALEDUCATIONN" => "Professionnel Éducation",
            "PROFESSIONALWORKSTATION" or "PROFESSIONALWORKSTATIONN" => "Professionnel pour les Stations de travail",
            "EDUCATION" or "EDUCATIONN" => "Éducation",
            "ENTERPRISE" or "ENTERPRISEN" => "Entreprise",
            "ENTERPRISES" or "ENTERPRISESN" or "IOTENTERPRISES" => "Entreprise LTSC",
            _ => null,
        };
        return edition is null ? generation : $"{generation} {edition}";
    }

    /// <summary>Le démarrage rapide repose sur la veille prolongée : sans elle, il est inactif quel que soit son réglage.</summary>
    public static bool? FastStartup(int? hiberboot, int? hiberbootPolicy, int? hibernateEnabled) =>
        hibernateEnabled == 0 ? false : (hiberbootPolicy ?? hiberboot) is { } value ? value != 0 : null;

    /// <summary>Le châssis prime : un ordinateur de bureau branché sur un onduleur déclare aussi une batterie.</summary>
    public static bool? IsLaptop(IReadOnlyList<int> chassisTypes, bool? hasBattery)
    {
        int[] portable = [8, 9, 10, 11, 12, 14, 30, 31, 32];
        int[] desktop = [3, 4, 5, 6, 7, 13, 15, 16, 17, 23, 24, 35, 36];
        if (chassisTypes.Any(portable.Contains))
        {
            return true;
        }

        return chassisTypes.Any(desktop.Contains) ? false : hasBattery;
    }

    /// <summary>Octet BatteryFlag de GetSystemPowerStatus.</summary>
    public static bool? HasBattery(byte batteryFlag) =>
        batteryFlag == byte.MaxValue ? null : (batteryFlag & 128) == 0;
}
