using PcOptimizer.Core.Startup.Parsing;

namespace PcOptimizer.Tests.Core.Startup.Parsing;

public class StartupCommandParserTests
{
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Windows\System32\rundll32.exe",
        @"C:\Windows\System32\cmd.exe",
        @"C:\Windows\System32\ctfmon.exe",
        @"C:\Windows\System32\shell32.dll",
        @"C:\Program Files\Mon App\app.exe",
        @"C:\Program Files\Mon App\aide.dll",
        @"C:\Outils\sans-extension.exe",
        @"C:\Users\Zoé\AppData\Local\Éditeur\Été.exe",
    };

    private readonly List<string> _probed = [];

    private StartupCommandEnvironment Environment => new()
    {
        GetVariable = name => name.ToUpperInvariant() switch
        {
            "PROGRAMFILES" => @"C:\Program Files",
            "LOCALAPPDATA" => @"C:\Users\Zoé\AppData\Local",
            "SYSTEMROOT" => @"C:\Windows",
            _ => null,
        },
        FileExists = path =>
        {
            _probed.Add(path);
            return path.StartsWith("C:", StringComparison.OrdinalIgnoreCase) ? _files.Contains(path) : null;
        },
        SearchDirectories = [@"C:\Windows\System32", @"C:\Windows"],
    };

    [Theory]
    [InlineData(@"""C:\Program Files\Mon App\app.exe""", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"""C:\Program Files\Mon App\app.exe"" --minimized ""x y""", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"""C:\Program Files\Mon App\app.exe""/silent", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"  ""C:\Program Files\Mon App\app.exe""  ", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"""C:\Program Files\Mon App\app.exe", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"C:\Program Files\Mon App\app.exe", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"C:\Program Files\Mon App\app.exe /tray -x", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"C:\Program Files\Mon App\app.exe ""C:\Program Files\Mon App\aide.dll""", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"C:\Program Files\Mon App\app", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"C:\Outils\sans-extension /x", @"C:\Outils\sans-extension.exe")]
    [InlineData(@"%ProgramFiles%\Mon App\app.exe -a", @"C:\Program Files\Mon App\app.exe")]
    [InlineData(@"""%LOCALAPPDATA%\Éditeur\Été.exe""", @"C:\Users\Zoé\AppData\Local\Éditeur\Été.exe")]
    [InlineData("ctfmon.exe", @"C:\Windows\System32\ctfmon.exe")]
    [InlineData("ctfmon /n", @"C:\Windows\System32\ctfmon.exe")]
    public void Programme_existant_retrouve(string command, string expected)
    {
        Assert.Equal(new StartupCommand(expected, false, null), StartupCommandParser.Parse(command, Environment), IgnoreCase);
    }

    [Theory]
    [InlineData(@"""C:\Absent\app.exe"" /x", @"C:\Absent\app.exe")]
    [InlineData(@"C:\Dossier absent\mon app.exe /x", @"C:\Dossier absent\mon app.exe")]
    [InlineData(@"C:\Absent\script.bat", @"C:\Absent\script.bat")]
    [InlineData(@"C:\Absent\outil -demarrer", @"C:\Absent\outil")]
    [InlineData(@"C:\Dossier absent\outil", @"C:\Dossier absent\outil")]
    public void Programme_absent_signale(string command, string expected)
    {
        Assert.Equal(new StartupCommand(expected, true, null), StartupCommandParser.Parse(command, Environment));
    }

    [Theory]
    [InlineData(@"""E:\Clé\app.exe"" /x", @"E:\Clé\app.exe")]
    [InlineData(@"E:\Mes jeux\Le jeu\app.exe /x", @"E:\Mes jeux\Le jeu\app.exe")]
    [InlineData(@"C:\%INCONNUE%\app.exe", @"C:\%INCONNUE%\app.exe")]
    [InlineData(@"%INCONNUE%\app.exe", null)]
    [InlineData("introuvable.exe /x", null)]
    [InlineData(@"dossier\app.exe", null)]
    [InlineData(@"C:app.exe", null)]
    public void Existence_inconnue_jamais_declaree_absente(string command, string? expected)
    {
        Assert.Equal(new StartupCommand(expected, null, null), StartupCommandParser.Parse(command, Environment));
    }

    [Theory]
    [InlineData(@"\\serveur\partage\app.exe", @"\\serveur\partage\app.exe")]
    [InlineData(@"""\\serveur\mon partage\app.exe"" /x", @"\\serveur\mon partage\app.exe")]
    [InlineData(@"\\serveur\mon partage\app.exe /x", @"\\serveur\mon partage\app.exe")]
    [InlineData(@"//serveur/partage/app.exe", @"//serveur/partage/app.exe")]
    [InlineData(@"\\?\UNC\serveur\partage\app.exe", @"\\?\UNC\serveur\partage\app.exe")]
    [InlineData(@"rundll32.exe \\serveur\partage\x.dll,Go", @"\\serveur\partage\x.dll")]
    public void Chemin_reseau_jamais_contacte(string command, string expected)
    {
        var parsed = StartupCommandParser.Parse(command, Environment);
        Assert.Equal(expected, parsed.ExecutablePath);
        Assert.Null(parsed.TargetMissing);
        Assert.DoesNotContain(_probed, p => p.Contains("serveur", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"rundll32.exe ""C:\Program Files\Mon App\aide.dll"",Demarrer /x", @"C:\Program Files\Mon App\aide.dll", false)]
    [InlineData(@"rundll32 ""C:\Program Files\Mon App\aide.dll,Demarrer""", @"C:\Program Files\Mon App\aide.dll", false)]
    [InlineData(@"rundll32.exe C:\Program Files\Mon App\aide.dll,Demarrer a, b", @"C:\Program Files\Mon App\aide.dll", false)]
    [InlineData(@"%SystemRoot%\System32\RUNDLL32.EXE shell32,Control_RunDLL", @"C:\Windows\System32\shell32.dll", false)]
    [InlineData(@"rundll32.exe C:\Absent\aide.dll,Demarrer", @"C:\Absent\aide.dll", true)]
    [InlineData("rundll32.exe inconnue.dll,Demarrer", null, null)]
    [InlineData("rundll32.exe", null, null)]
    public void Rundll32_designe_la_dll(string command, string? expected, bool? missing)
    {
        Assert.Equal(new StartupCommand(expected, missing, "rundll32"), StartupCommandParser.Parse(command, Environment));
    }

    [Theory]
    [InlineData(@"cmd /c start C:\Absent\x.bat", @"C:\Windows\System32\cmd.exe", "cmd", null)]
    [InlineData(@"C:\Absent\wscript.exe x.vbs", @"C:\Absent\wscript.exe", "wscript", true)]
    public void Programme_generique_signale_comme_tel(string command, string expected, string host, bool? missing)
    {
        Assert.Equal(new StartupCommand(expected, missing, host), StartupCommandParser.Parse(command, Environment));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"")]
    [InlineData("\"\" /x")]
    public void Commande_vide_inconnue(string? command)
    {
        Assert.Equal(StartupCommand.Unknown, StartupCommandParser.Parse(command, Environment));
    }

    [Fact]
    public void Le_premier_espace_qui_donne_un_fichier_gagne_comme_dans_Windows()
    {
        _files.Add(@"C:\Program.exe");
        Assert.Equal(
            @"C:\Program.exe",
            StartupCommandParser.Parse(@"C:\Program Files\Mon App\app.exe", Environment).ExecutablePath);
    }

    [Fact]
    public void Programme_et_arguments_separes_sans_ambiguite()
    {
        _files.Add(@"C:\Program.exe");
        Assert.Equal(
            new StartupCommand(@"C:\Program Files\Mon App\app.exe", false, null),
            StartupCommandParser.Parse(@"%ProgramFiles%\Mon App\app.exe", "/x", Environment));
        Assert.Equal(
            new StartupCommand(@"C:\Program Files\Mon App\aide.dll", false, "rundll32"),
            StartupCommandParser.Parse("rundll32.exe", @"""%ProgramFiles%\Mon App\aide.dll"",Go", Environment));
        Assert.Equal(StartupCommand.Unknown, StartupCommandParser.Parse(null, "/x", Environment));
    }

    [Fact]
    public void Commande_demesuree_traitee_sans_explosion()
    {
        var parsed = StartupCommandParser.Parse(@"C:\a " + string.Join(' ', Enumerable.Repeat("b", 10_000)), Environment);
        Assert.NotNull(parsed.ExecutablePath);
        Assert.True(_probed.Count < 100);
    }

    [Theory]
    [InlineData("100 % sûr", "100 % sûr")]
    [InlineData("%SYSTEMROOT%", @"C:\Windows")]
    [InlineData("%X%SYSTEMROOT%", @"%XC:\Windows")]
    [InlineData("%%SYSTEMROOT%%", @"%C:\Windows%")]
    [InlineData("%INCONNUE%", "%INCONNUE%")]
    [InlineData("%", "%")]
    [InlineData(null, "")]
    public void Variables_remplacees_seulement_si_connues(string? text, string expected)
    {
        Assert.Equal(expected, StartupCommandParser.Expand(text, Environment.GetVariable));
    }

    private static readonly IEqualityComparer<StartupCommand> IgnoreCase = EqualityComparer<StartupCommand>.Create(
        (a, b) => a!.TargetMissing == b!.TargetMissing && a.Host == b.Host
            && string.Equals(a.ExecutablePath, b.ExecutablePath, StringComparison.OrdinalIgnoreCase),
        c => c.TargetMissing.GetHashCode());
}
