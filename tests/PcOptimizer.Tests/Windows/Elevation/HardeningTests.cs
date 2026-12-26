using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Safety;
using PcOptimizer.Tests.Windows.Cleaning;
using PcOptimizer.Windows.Cleaning;
using PcOptimizer.Windows.Elevation;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Elevation;

public class HardeningTests
{
    [Theory]
    [InlineData("kernel32", "kernel32.dll")]
    [InlineData("advapi32.dll", "advapi32.dll")]
    [InlineData("winspool.drv", "winspool.drv")]
    [InlineData("pcopt-inexistant", null)]
    [InlineData(@"..\kernel32", null)]
    [InlineData(@"C:\Windows\System32\kernel32.dll", null)]
    [InlineData("", null)]
    public void Une_DLL_de_Windows_n_est_cherchee_que_dans_System32(string name, string? expected) =>
        Assert.Equal(
            expected is null ? null : Path.Combine(Environment.SystemDirectory, expected),
            NativeLibraryHardening.FindSystemLibrary(name),
            ignoreCase: true);

    [Fact]
    public void Les_dossiers_autour_du_programme_sont_lus_et_controles()
    {
        using var temp = new TempFolder();
        var executable = temp.File(@"appli\PCOptimizer.exe");
        temp.Folder(@"appli\sous-dossier");
        temp.File(@"extraction\wpfgfx_cor3.dll");
        string[] search = [temp.Combine("appli") + @"\", temp.Combine("extraction") + @"\", temp.Combine("absent"), ""];
        var clean = LaunchSurroundingsReader.Read(executable, search, []);
        Assert.Equal(["PCOptimizer.exe"], clean.ExecutableFolderFiles);
        Assert.Equal(["wpfgfx_cor3.dll"], clean.ExtractionFolderEntries);
        Assert.Null(Find(clean));

        temp.File(@"appli\version.dll");
        Assert.Contains("version.dll", Find(LaunchSurroundingsReader.Read(executable, search, [])), StringComparison.Ordinal);
        File.Delete(temp.Combine("appli", "version.dll"));
        temp.Folder(@"appli\version");
        Assert.Null(Find(LaunchSurroundingsReader.Read(executable, search, [])));
        var redirection = temp.Folder(@"appli\PCOptimizer.exe.local");
        Assert.Contains(".local", Find(LaunchSurroundingsReader.Read(executable, search, [])), StringComparison.Ordinal);
        Directory.Delete(redirection);
        temp.File(@"extraction\kernel32.dll");
        Assert.Contains("kernel32.dll", Find(LaunchSurroundingsReader.Read(executable, search, [])), StringComparison.Ordinal);
    }

    [Fact]
    public void Le_controle_reel_ne_leve_jamais_d_erreur() =>
        Assert.Null(Record.Exception(LaunchSurroundingsReader.FindProblem));

    [SkippableFact]
    public void Le_dossier_de_travail_est_reserve_aux_administrateurs_puis_supprime()
    {
        Skip.IfNot(Environment.IsPrivilegedProcess, "Réservé à un processus administrateur.");
        using var pc = new FakePc();

        // C:\Windows fictif : la liste noire n'accepte de supprimer que dans son dossier Temp.
        var parent = pc.Folder.Folder(@"Windows\Temp");
        var cleaner = new ScratchFolderCleaner(pc.Files, new PathGuard(pc, new WindowsPathResolver()));
        string path;
        using (var scratch = ProtectedScratchFolder.Create(parent, cleaner))
        {
            path = scratch.Path;
            var security = new DirectoryInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().ToList();
            Assert.Equal(2, rules.Count);
            Assert.All(rules, r => Assert.True(
                (r.IdentityReference.Equals(system) || r.IdentityReference.Equals(administrators))
                && r.AccessControlType == AccessControlType.Allow));
            Assert.Equal(administrators, security.GetOwner(typeof(SecurityIdentifier)));
            FakePc.Write(Path.Combine(path, "DISM", "fr", "a.dll"));
        }

        Assert.False(Directory.Exists(path));
        Assert.True(Directory.Exists(parent));
    }

    private static string? Find(LaunchSurroundings surroundings) =>
        LaunchSafety.FindProblem(surroundings, name => NativeLibraryHardening.FindSystemLibrary(name) is not null);
}
