using PcOptimizer.Core.Startup;

namespace PcOptimizer.Tests.Core.Startup;

public class StartupProtectionTests
{
    private static StartupEntry Entry(string name, string? publisher = null, string? path = null, string? command = null) => new()
    {
        Id = "x", Name = name, Publisher = publisher, ExecutablePath = path, Command = command, Source = StartupSource.RegistryMachine, IsEnabled = true,
    };

    [Theory]
    [InlineData("SecurityHealth", null, null, null)]
    [InlineData("Autre", null, @"C:\Windows\System32\SecurityHealthSystray.exe", null)]
    [InlineData("Autre", null, null, @"%windir%\system32\SecurityHealthSystray.exe")]
    public void La_securite_de_windows_est_protegee(string name, string? publisher, string? path, string? command) =>
        Assert.Equal(StartupProtection.WindowsSecurityReason, StartupProtection.FindReason(Entry(name, publisher, path, command)));

    [Theory]
    [InlineData("AvastUI.exe", null, null)]
    [InlineData("x", "Bitdefender SRL", null)]
    [InlineData("x", "ESET, spol. s r.o.", null)]
    [InlineData("x", "Kaspersky Lab JSC", null)]
    [InlineData("x", "McAfee, LLC", null)]
    [InlineData("x", null, "\"C:\\Program Files\\ESET\\ESET Security\\ecmds.exe\" /run /hide")]
    [InlineData("x", null, @"C:\Program Files\Malwarebytes\Anti-Malware\mbamtray.exe")]
    [InlineData("G DATA", null, null)]
    public void Les_antivirus_connus_sont_proteges(string name, string? publisher, string? command) =>
        Assert.Equal(StartupProtection.AntivirusReason, StartupProtection.FindReason(Entry(name, publisher, command: command)));

    [Theory]
    [InlineData("Discord", "Discord Inc.")]
    [InlineData("Reset Tool", "Reset Software")] // contient « eset »
    [InlineData("Average Joe", "Pandora Media")]
    [InlineData("Spotify", null)]
    [InlineData("OneDrive", "Microsoft Corporation")]
    [InlineData("Realtek HD Audio", "Realtek Semiconductor")]
    [InlineData("SynTPEnh", "Synaptics Incorporated")]
    public void Les_autres_programmes_restent_modifiables(string name, string? publisher) =>
        Assert.Null(StartupProtection.FindReason(Entry(name, publisher)));

    [Theory]
    [InlineData("OneDrive", "Microsoft Corporation", "sauvegarde")]
    [InlineData("GoogleDriveFS", "Google LLC", "sauvegarde")]
    [InlineData("Dropbox", "Dropbox, Inc.", "sauvegarde")]
    [InlineData("iCloudServices", "Apple Inc.", "sauvegarde")]
    [InlineData("Acronis True Image", "Acronis International GmbH", "sauvegarde")]
    [InlineData("Veeam.EndPoint.Tray", null, "sauvegarde")]
    [InlineData("Reflect UI", "Macrium Software", "sauvegarde")]
    [InlineData("x", "EaseUS", "sauvegarde")]
    [InlineData("SynTPEnh", null, "pavé tactile")]
    [InlineData("x", "ELAN Microelectronics Corp.", "pavé tactile")]
    [InlineData("RTHDVCPL", null, "son")]
    [InlineData("x", "Waves Audio Ltd.", "son")]
    [InlineData("NvBackend", null, "carte graphique")]
    [InlineData("IgfxTray", null, "carte graphique")]
    public void Les_utilitaires_de_pilotes_et_de_sauvegarde_avertissent_sans_bloquer(string name, string? publisher, string expected) =>
        Assert.Contains(expected, StartupProtection.FindWarning(Entry(name, publisher)), StringComparison.Ordinal);

    [Theory]
    [InlineData("Discord", "Discord Inc.")]
    [InlineData("Lamda", "Microwaves SA")]
    public void Un_programme_ordinaire_n_avertit_pas(string name, string publisher) =>
        Assert.Null(StartupProtection.FindWarning(Entry(name, publisher)));

    [Theory]
    [InlineData(null, "\"C:\\Program Files\\A B\\app.exe\" --x", "app")]
    [InlineData(null, @"C:\Program Files\A B\app.exe /min", "app")]
    [InlineData(null, "rundll32 x.dll,Entree", "rundll32")]
    [InlineData(@"C:\x\Vrai.exe", "autre.exe", "Vrai")]
    [InlineData(null, "", null)]
    [InlineData(null, null, null)]
    [InlineData(@"C:\dossier\", null, null)]
    public void Nom_du_programme(string? path, string? command, string? expected) =>
        Assert.Equal(expected, StartupProtection.FileName(Entry("n", null, path, command)));
}
