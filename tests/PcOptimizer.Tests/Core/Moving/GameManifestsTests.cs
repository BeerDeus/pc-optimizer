using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

public class GameManifestsTests
{
    [Fact]
    public void Bibliotheques_steam_nouveau_format()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "apps" { "228980" "12345" }
                }
                // commentaire
                "1"
                {
                    "path"		"D:\\Jeux \"été\""
                }
                "2" { "path" "D:\\SteamLibrary" }
                "contentstatsid"		"-123"
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], GameManifests.ParseSteamLibraries(vdf));
    }

    [Fact]
    public void Bibliotheques_steam_ancien_format() => Assert.Equal(
        [@"D:\Jeux"],
        GameManifests.ParseSteamLibraries("""
            "LibraryFolders" { "TimeNextStatsReport" "1" "1" "D:\\Jeux" }
            """));

    [Theory]
    [InlineData("")]
    [InlineData("\"libraryfolders\" {")]
    [InlineData("\"libraryfolders\" { \"0\" { \"path\" \"C:\\\\x")]
    [InlineData("}")]
    [InlineData("\"libraryfolders\" \"x\"")]
    public void Fichier_steam_abime_ignore(string vdf) => Assert.Empty(GameManifests.ParseSteamLibraries(vdf));

    [Fact]
    public void Imbrication_hostile_refusee() =>
        Assert.Null(VdfParser.Parse(string.Concat(Enumerable.Repeat("\"a\" { ", 100_000))));

    [Fact]
    public void Jeu_steam()
    {
        const string acf = """
            "AppState" { "appid" "620" "name" "Portal 2" "installdir" "Portal 2" "SizeOnDisk" "13000000000" }
            """;
        Assert.Equal(
            new(GameLauncher.Steam, "Portal 2", @"D:\Jeux\steamapps\common\Portal 2", 13_000_000_000, false),
            GameManifests.ParseSteamApp(acf, @"D:\Jeux", @"C:\"));
        Assert.Null(GameManifests.ParseSteamApp(acf.Replace("\"installdir\" \"Portal 2\"", "\"installdir\" \"..\"", StringComparison.Ordinal), @"D:\Jeux", @"C:\"));
    }

    [Fact]
    public void Jeu_epic()
    {
        const string json = """{ "DisplayName": "Fortnite", "InstallLocation": "C:/Jeux/Fortnite", "InstallSize": 42 }""";
        Assert.Equal(new(GameLauncher.Epic, "Fortnite", @"C:\Jeux\Fortnite", 42, true), GameManifests.ParseEpicItem(json, @"C:\"));
        Assert.Null(GameManifests.ParseEpicItem("{ pas du json", @"C:\"));
        Assert.Null(GameManifests.ParseEpicItem("[]", @"C:\"));
        Assert.Null(GameManifests.ParseEpicItem("""{ "DisplayName": "Sans emplacement" }""", @"C:\"));
    }

    [Theory]
    [InlineData(GameLauncher.Steam)]
    [InlineData(GameLauncher.Epic)]
    public void Guide_present(GameLauncher launcher)
    {
        Assert.True(GameMoveGuide.Steps(launcher).Count >= 3);
        Assert.Contains(GameMoveGuide.LauncherName(launcher), GameMoveGuide.Sentence(launcher), StringComparison.Ordinal);
    }
}
