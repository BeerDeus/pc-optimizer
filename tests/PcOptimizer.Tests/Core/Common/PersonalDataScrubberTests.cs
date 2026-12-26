using PcOptimizer.Core.Common;

namespace PcOptimizer.Tests.Core.Common;

public class PersonalDataScrubberTests
{
    private static string Scrub(string text, string? user = "Marc", string? machine = "PC-MARC", params string[] profiles) =>
        new PersonalDataScrubber(user, machine, profiles).Scrub(text);

    [Theory]
    [InlineData("Outil de Marc", "Outil de [utilisateur]")]
    [InlineData("MARC_sync", "[utilisateur]_sync")]
    [InlineData("Marché Marcel", "Marché Marcel")] // mot entier seulement
    [InlineData("Partage PC-Marc", "Partage [ce PC]")] // le nom le plus long d'abord
    [InlineData(@"Lit C:\Users\Marc Dupont\a b.txt", "Lit [emplacement]")]
    [InlineData("\"C:\\Mes trucs\\x.exe\" /min", "\"[emplacement]\" /min")]
    [InlineData(@"Voir \\serveur\partage privé\x", "Voir [emplacement]")]
    [InlineData("d:/jeux/x", "[emplacement]")]
    [InlineData("SID S-1-5-21-1-2-3-1001.", "SID [identifiant].")]
    [InlineData("App {8D4F1D2A-1111-2222-3333-444455556666}", "App [identifiant]")]
    [InlineData("GoogleUpdateTaskUserS-1-5-21-111-222-333-1001Core", "GoogleUpdateTaskUser[identifiant]Core")]
    [InlineData("MicrosoftEdgeUpdateTaskUserS-1-5-21-111-222-333-1001UA", "MicrosoftEdgeUpdateTaskUser[identifiant]UA")]
    [InlineData("Agent_8D4F1D2A-1111-2222-3333-444455556666", "Agent_[identifiant]")]
    [InlineData("vers 10.0.0.12", "vers [identifiant]")]
    [InlineData("vers fe80::1ff:fe23:4567:890a%12", "vers [identifiant]")]
    [InlineData("a.b+c@exemple.co.uk", "[identifiant]")]
    [InlineData("Disque C: 4,1 Go à 10:32:05", "Disque C: 4,1 Go à 10:32:05")]
    [InlineData("Version 1.2.3 et 300.1.2.3", "Version 1.2.3 et 300.1.2.3")]
    public void Nettoyage(string text, string expected) => Assert.Equal(expected, Scrub(text));

    [Fact]
    public void Un_nom_long_est_retire_meme_colle_a_un_autre_mot()
    {
        Assert.Equal("Sync[utilisateur]Tool", Scrub("SyncJeanDupontTool", "JeanDupont"));
        Assert.Equal("Alimentation", Scrub("Alimentation", "Al"));
        Assert.Equal("[utilisateur] Player", Scrub("Al Player", "Al"));
    }

    [Fact]
    public void Le_dossier_de_profil_peut_differer_du_nom_de_compte()
    {
        Assert.Equal("Copie de [utilisateur]", Scrub("Copie de marcd", "Marc", null, @"C:\Users\marcd\"));
        Assert.Equal("Dans [emplacement]", Scrub("Dans /home/marcd/x", null, null, "/home/marcd")[..18]);
    }

    [Fact]
    public void Un_mot_courant_reste_dans_nos_phrases_mais_pas_dans_les_noms_de_programmes()
    {
        var scrubber = new PersonalDataScrubber("Windows", "Go");
        Assert.Equal("Windows a 4 Go", scrubber.ScrubSentence("Windows a 4 Go"));
        Assert.Equal("[utilisateur] Tool", scrubber.Scrub("Windows Tool"));
    }

    [Fact]
    public void Les_deux_formes_d_un_accent_sont_reconnues()
    {
        Assert.Equal("[utilisateur]", Scrub("E\u0301ric", "\u00C9ric"));
        Assert.Equal("[utilisateur]", Scrub("\u00C9RIC", "E\u0301ric"));
    }

    [Fact]
    public void Un_nom_avec_des_caracteres_speciaux_ou_absent_ne_casse_rien()
    {
        Assert.Equal("x [utilisateur] y", Scrub("x a.b(c y", "a.b(c"));
        Assert.Equal("axbxc", Scrub("axbxc", "a.b.c"));
        Assert.Equal("texte", Scrub("texte", null, " "));
        Assert.Equal("[utilisateur] \uFFFD", Scrub("Marc \uD800"));
    }
}
