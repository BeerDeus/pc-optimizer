using System.IO;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Safety;

public class WindowsSafetyTests
{
    private readonly WindowsPathResolver _resolver = new();

    [Fact]
    public void Junction_resolue_y_compris_pour_un_element_inexistant()
    {
        using var temp = new TempFolder();
        var target = temp.Folder("cible");
        temp.Junction("lien", target);
        Assert.Equal(target, _resolver.Resolve(temp.Combine("lien")), ignoreCase: true);
        Assert.Equal(Path.Combine(target, "nouveau", "x"), _resolver.Resolve(temp.Combine("lien", "nouveau", "x")), ignoreCase: true);
    }

    [Fact]
    public void Lien_casse_non_resolu()
    {
        using var temp = new TempFolder();
        var target = temp.Folder("cible");
        var link = temp.Junction("lien", target);
        Directory.Delete(target);
        Assert.Null(_resolver.Resolve(link));
        Assert.Null(_resolver.Resolve(Path.Combine(link, "x")));
    }

    [Fact]
    public void Les_vrais_dossiers_systeme_sont_refuses()
    {
        // Lecture seule : on interroge le contrôle, aucun de ces dossiers n'est touché.
        var locations = new WindowsSystemLocations();
        var all = locations.Get();
        var guard = new PathGuard(locations, _resolver);
        string[] forbidden =
        [
            all.SystemDrive, all.WindowsDirectory, all.ProgramData, all.UsersDirectory, all.UserProfile,
            all.LocalAppData, all.RoamingAppData, all.AppDataDirectory, .. all.ProgramFilesDirectories,
            Path.Combine(all.WindowsDirectory, "System32"), Path.Combine(all.SystemDrive, "pagefile.sys"),
        ];
        foreach (var path in forbidden)
        {
            Assert.False(guard.CheckMoveSource(path).IsAllowed, path);
            Assert.False(guard.CheckMoveDestination(path).IsAllowed, path);
        }
    }

    [Fact]
    public void Junction_reelle_vers_Windows_refusee()
    {
        using var temp = new TempFolder();
        var locations = new WindowsSystemLocations().Get();
        var link = temp.Junction("innocent", locations.WindowsDirectory);
        // Emplacements fictifs pour AppData : le dossier temporaire y vit et serait refusé pour cette seule raison.
        var guard = new PathGuard(
            new FixedLocations(locations with
            {
                UsersDirectory = @"Z:\Users",
                UserProfile = @"Z:\Users\x",
                LocalAppData = @"Z:\Users\x\AppData\Local",
                RoamingAppData = @"Z:\Users\x\AppData\Roaming",
                AppDataDirectory = @"Z:\Users\x\AppData\Local\PCOptimizer",
            }),
            _resolver);
        Assert.Equal(GuardReason.SystemFolder, guard.CheckMoveSource(Path.Combine(link, "System32")).Reason);
    }

    private sealed class FixedLocations(SystemLocations locations) : ISystemLocationsProvider
    {
        public SystemLocations Get() => locations;
    }
}
