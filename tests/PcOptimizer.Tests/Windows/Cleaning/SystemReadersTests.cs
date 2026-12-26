using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Cleaning;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Cleaning;

/// <summary>Lectures seules du vrai système. Aucun outil n'est lancé, aucun service arrêté, rien n'est vidé.</summary>
public class SystemReadersTests
{
    [Fact]
    public void Les_lectures_ne_levent_jamais_d_erreur()
    {
        var status = new WindowsHibernation(new WindowsSystemLocations()).Read();
        Assert.True(status.FileSizeBytes is null or >= 0);
        Assert.True(Enum.IsDefined(new WindowsUpdateActivity().Read()));
        Assert.All(new WindowsRecycleBin().Query(), u => Assert.True(u.Bytes >= 0 && u.Items >= 0));

        // Absent de Windows Server : la liste est alors illisible, jamais inventée.
        _ = new WindowsRestorePoints().List();
        _ = new WindowsRestorePoints().IsProtectionEnabled();
    }

    [Theory]
    [InlineData("")]
    [InlineData("C:")]
    [InlineData(@"C:\Users")]
    [InlineData(@"\\serveur\partage")]
    public void Vider_la_corbeille_exige_une_racine_precise(string root) =>
        Assert.Throws<ArgumentException>(() => new WindowsRecycleBin().Empty(root));

    [Fact]
    public void Les_composants_Windows_Update_sont_les_bons()
    {
        Assert.Equal(Type.GetTypeFromProgID("Microsoft.Update.Installer")?.GUID, WindowsUpdateActivity.UpdateInstaller);
        Assert.Equal(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo")?.GUID, WindowsUpdateActivity.UpdateSystemInfo);
    }

    [Fact]
    public void L_etat_des_services_est_lu_sans_les_modifier()
    {
        var services = new WindowsServices();
        Assert.Equal(ServiceRunState.Missing, services.GetState("pcopt-inexistant"));
        Assert.Equal(ServiceRunState.Running, services.GetState("RpcSs"));
        Assert.Throws<ServiceControlException>(() => services.Stop("pcopt-inexistant", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Un_programme_ouvert_est_reconnu()
    {
        using var current = Process.GetCurrentProcess();
        var programs = new WindowsRunningPrograms();
        Assert.True(programs.IsRunning(current.ProcessName));
        Assert.False(programs.IsRunning("pcopt-inexistant"));
    }

    [Theory]
    [InlineData(SystemCommand.HibernationOn, "powercfg.exe", "/hibernate on")]
    [InlineData(SystemCommand.HibernationOff, "powercfg.exe", "/hibernate off")]
    [InlineData(SystemCommand.AnalyzeComponentStore, "dism.exe", @"/English /Online /Cleanup-Image /AnalyzeComponentStore /ScratchDir:C:\protégé")]
    [InlineData(SystemCommand.CleanComponentStore, "dism.exe", @"/Online /Cleanup-Image /StartComponentCleanup /ScratchDir:C:\protégé")]
    public void Les_outils_sont_decrits_par_chemin_absolu_sans_etre_lances(SystemCommand command, string tool, string arguments)
    {
        var info = WindowsSystemCommands.Describe(command, @"C:\protégé");
        Assert.Equal(Path.Combine(Environment.SystemDirectory, tool), info.FileName, ignoreCase: true);
        Assert.True(File.Exists(info.FileName));
        Assert.Equal(arguments, string.Join(' ', info.ArgumentList));
        Assert.DoesNotContain(info.ArgumentList, a => a.Contains("ResetBase", StringComparison.OrdinalIgnoreCase));
        Assert.False(info.UseShellExecute);
        Assert.Equal((@"C:\protégé", @"C:\protégé"), (info.Environment["TEMP"], info.Environment["TMP"]));
        Assert.Equal(new WindowsSystemLocations().Get().WindowsDirectory, info.Environment["SystemRoot"], ignoreCase: true);
        Assert.DoesNotContain(info.Environment.Keys, k => k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase));
    }
}
