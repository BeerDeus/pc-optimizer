using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class ProgramNamesTests
{
    [Theory]
    [InlineData("MsMpEng", "Antimalware Service Executable", "Antivirus de Windows")]
    [InlineData("SVCHOST", null, "Services de Windows")]
    [InlineData("chrome", "Google Chrome", "Google Chrome")]
    [InlineData("outil", " ", "outil")]
    public void Les_programmes_de_windows_ont_un_nom_simple(string name, string? displayName, string expected) =>
        Assert.Equal(expected, ProgramNames.Display(new ProcessUsage { Name = name, DisplayName = displayName }));

    [Theory]
    [InlineData("SecurityHealthSystray.exe", "Sécurité Windows")]
    [InlineData("inconnu.exe", null)]
    [InlineData(null, null)]
    public void Accepte_un_nom_de_fichier(string? file, string? expected) => Assert.Equal(expected, ProgramNames.Find(file));
}
