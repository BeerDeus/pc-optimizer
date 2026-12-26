using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Tests.Core.Elevation;

public class LaunchSafetyTests
{
    private static readonly LaunchSurroundings Clean = new()
    {
        ExecutableName = "PCOptimizer.exe",
        ExecutableFolderFiles = ["PCOptimizer.exe", "PCOptimizer.exe.sha256", "facture.pdf", "monjeu.dll", "LISEZMOI"],
        ExtractionFolderEntries = ["wpfgfx_cor3.dll", "PresentationNative_cor3.dll", "vcruntime140_cor3.dll"],
        UserVariables = ["Path", "TEMP", "TMP", "OneDrive"],
    };

    [Fact]
    public void Un_dossier_ordinaire_est_accepte() => Assert.Null(Find(Clean));

    [Theory]
    [InlineData("version.dll")]
    [InlineData("KERNEL32.DLL")]
    [InlineData("kernel32")]
    [InlineData("PCOptimizer.exe.local")]
    [InlineData("PCOptimizer.runtimeconfig.dev.json")]
    [InlineData("pcoptimizer.deps.json")]
    public void Un_fichier_au_nom_d_une_DLL_de_Windows_a_cote_du_programme_est_refuse(string file) =>
        Assert.Contains(file, Find(Clean with { ExecutableFolderFiles = [.. Clean.ExecutableFolderFiles, file] }), StringComparison.Ordinal);

    [Theory]
    [InlineData("kernel32.dll")]
    [InlineData("inconnu.dll")]
    [InlineData("sous-dossier")]
    public void Tout_intrus_dans_le_dossier_d_extraction_est_refuse(string file) =>
        Assert.Contains(file, Find(Clean with { ExtractionFolderEntries = [.. Clean.ExtractionFolderEntries, file] }), StringComparison.Ordinal);

    [Theory]
    [InlineData("DOTNET_GCPath")]
    [InlineData("dotnet_DiagnosticPorts")]
    [InlineData("CORECLR_PROFILER")]
    [InlineData("COMPlus_GCName")]
    [InlineData("COR_ENABLE_PROFILING")]
    public void Une_variable_qui_agit_sur_NET_est_refusee(string name) =>
        Assert.Contains(name, Find(Clean with { UserVariables = ["Path", name] }), StringComparison.Ordinal);

    private static string? Find(LaunchSurroundings surroundings) =>
        LaunchSafety.FindProblem(surroundings, name => name.ToUpperInvariant() is "KERNEL32" or "VERSION");
}
