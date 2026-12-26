using System.IO;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Moving;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Moving;

public class WindowsDetectionTests
{
    [Fact]
    public void Dossiers_connus_lus_sans_rien_changer()
    {
        // Lecture seule du vrai système. SetPath n'est volontairement appelé par aucun test.
        var service = new WindowsKnownFolderService(new WindowsSystemLocations(), new WindowsOneDriveDetector(new WindowsPathResolver()));
        var folders = service.List();
        Assert.NotEmpty(folders);
        Assert.All(folders, f =>
        {
            Assert.True(Path.IsPathFullyQualified(f.CurrentPath), f.CurrentPath);
            Assert.Equal(f.CurrentPath, service.GetPath(f.Id));
        });
        Assert.Contains(folders, f => f is { Id: KnownFolderId.Documents, DisplayName: "Documents" });
    }

    [Fact]
    public void Racine_onedrive_reconnue_directement_et_par_un_lien()
    {
        using var temp = new TempFolder();
        var real = temp.Folder("OneDrive réel");
        var link = temp.Junction("OneDrive", real);
        var detector = new WindowsOneDriveDetector(new WindowsPathResolver(), () => [link]);
        Assert.Equal(link, detector.FindOneDriveRoot(Path.Combine(link, "Documents")), ignoreCase: true);
        Assert.Equal(link, detector.FindOneDriveRoot(Path.Combine(real, "Documents")), ignoreCase: true);
        Assert.Equal(link, detector.FindOneDriveRoot(link), ignoreCase: true);
        Assert.Null(detector.FindOneDriveRoot(real + " 2"));
        Assert.Null(detector.FindOneDriveRoot(@"\\serveur\x"));
    }

    [Fact]
    public void Lecture_reelle_du_registre_onedrive_sans_erreur() =>
        _ = new WindowsOneDriveDetector(new WindowsPathResolver()).FindOneDriveRoot(@"C:\Données");

    [Fact]
    public async Task Jeux_steam_et_epic_detectes()
    {
        using var temp = new TempFolder();
        var steam = temp.Folder("Steam");
        var library = temp.Folder("Bibliothèque");
        temp.File("Steam\\steamapps\\libraryfolders.vdf", $$"""
            "libraryfolders" { "0" { "path" "{{steam.Replace(@"\", @"\\", StringComparison.Ordinal)}}" } "1" { "path" "{{library.Replace(@"\", @"\\", StringComparison.Ordinal)}}" } }
            """);
        temp.File("Bibliothèque\\steamapps\\appmanifest_620.acf", """
            "AppState" { "name" "Portal 2" "installdir" "Portal 2" "SizeOnDisk" "1000" }
            """);
        temp.File("Bibliothèque\\steamapps\\appmanifest_1.acf", "\"AppState\" { abîmé");
        temp.File("ProgramData\\Epic\\EpicGamesLauncher\\Data\\Manifests\\a.item", """
            { "DisplayName": "Fortnite", "InstallLocation": "D:\\Jeux\\Fortnite", "InstallSize": 5 }
            """);
        var locations = new Locations(new WindowsSystemLocations().Get() with { ProgramData = temp.Combine("ProgramData") });
        var games = await new GameDetector(locations, () => [steam.Replace('\\', '/')]).DetectAsync(default);
        Assert.Equal(["Fortnite", "Portal 2"], games.Select(g => g.Name));
        Assert.Equal(Path.Combine(library, "steamapps", "common", "Portal 2"), games[1].InstallPath, ignoreCase: true);
    }

    [Fact]
    public async Task Detection_reelle_des_jeux_sans_erreur() =>
        Assert.NotNull(await new GameDetector(new WindowsSystemLocations()).DetectAsync(default));

    private sealed class Locations(SystemLocations locations) : ISystemLocationsProvider
    {
        public SystemLocations Get() => locations;
    }
}
