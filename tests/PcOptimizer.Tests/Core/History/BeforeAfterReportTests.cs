using System.Net;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.History;
using PcOptimizer.Tests.Core.Diagnostics;

namespace PcOptimizer.Tests.Core.History;

public class BeforeAfterReportTests
{
    private const long Go = 1024L * 1024 * 1024;
    private static readonly DateTimeOffset Since = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);

    private static string Html(params HistoryEntry[] entries)
    {
        var html = new BeforeAfterReport(new PersonalDataScrubber("Marc", "PC-MARC", [@"C:\Users\Marc"]), new ManualTime()).ToHtml(entries, Since);
        HtmlAssert.IsSelfContained(html);
        HtmlAssert.IsWellFormed(html);
        return WebUtility.HtmlDecode(html).Replace('\u00A0', ' ');
    }

    private static Dictionary<string, long> Free(params (string Root, long Go)[] values) => values.ToDictionary(v => v.Root, v => v.Go * Go);

    [Fact]
    public void Compare_la_premiere_mesure_a_la_derniere_pour_chaque_disque()
    {
        var html = Html(
            Entries.Create("Second", date: Since.AddDays(2), freed: 2 * Go) with { FreeBefore = Free((@"C:\", 14)), FreeAfter = Free((@"C:\", 16), (@"D:\", 90)) },
            Entries.Create("Premier", date: Since.AddDays(1), freed: 3 * Go) with { FreeBefore = Free((@"C:\", 10), (@"D:\", 100)), FreeAfter = Free((@"C:\", 13)) });
        Assert.Contains("C:</th><td class=\"num\">10 Go</td><td class=\"num\">16 Go</td><td class=\"num\">+6 Go", html, StringComparison.Ordinal);
        Assert.Contains("D:</th><td class=\"num\">100 Go</td><td class=\"num\">90 Go</td><td class=\"num\">-10 Go", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"display\">5 Go</p>", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("Premier", StringComparison.Ordinal) < html.IndexOf("Second", StringComparison.Ordinal));
    }

    [Fact]
    public void Ce_qui_n_a_pas_ete_mesure_est_inconnu()
    {
        var html = Html(Entries.Create(date: Since) with { FreeAfter = Free((@"C:\", 16)) });
        Assert.Contains("<p class=\"display\">inconnu</p>", html, StringComparison.Ordinal);
        Assert.Contains("C:</th><td class=\"num\">inconnu</td><td class=\"num\">16 Go</td><td class=\"num\">inconnu", html, StringComparison.Ordinal);
        Assert.Contains("Pour 1 action, l'espace libéré n'a pas pu être mesuré", html, StringComparison.Ordinal);
        Assert.Contains("l'espace libre n'a pas été mesuré", Html(Entries.Create(date: Since)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Les_actions_annulees_ou_anterieures_ne_gonflent_pas_le_total()
    {
        var html = Html(
            Entries.Create("Ancienne", date: Since.AddDays(-1), freed: 50 * Go),
            Entries.Create("Refusée", outcome: ActionOutcome.Cancelled, date: Since, freed: 40 * Go),
            Entries.Create("Veille", HistoryKind.Hibernation, date: Since, freed: 6 * Go) with { UndoneAt = Since.AddDays(1) },
            Entries.Create("Retour", HistoryKind.Undo, date: Since.AddDays(1), freed: -6 * Go),
            Entries.Create("Gardée", date: Since, freed: Go));
        Assert.Contains("<p class=\"display\">1 Go</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Ancienne", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Refusée", html, StringComparison.Ordinal);
        Assert.Contains("Réussi, puis annulé", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Aucune_donnee_personnelle_ni_emplacement()
    {
        var html = Html(Entries.Create(@"Déplacer C:\Users\Marc\Photos", HistoryKind.Move, date: Since) with
        {
            Summary = @"Outil de Marc sur PC-MARC. Copié vers D:\Marc\Photos de Zoé",
            Issues = [new(@"C:\Users\Marc\secret.txt", "verrouillé par Marc"), new("b", "c")],
            FreeBefore = Free((@"C:\Users\Marc\Montage\", 1)),
            Undo = UndoPayloads.ForStartup("RegistryUser|Marc", true),
        });
        Assert.All(new[] { "Marc", "Photos", "Zoé", "secret", "Montage" }, t => Assert.DoesNotContain(t, html, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("2 éléments ignorés", html, StringComparison.Ordinal);
        Assert.Contains("Autre disque", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Une_periode_sans_action_le_dit() =>
        Assert.Contains("Aucune action n'a été faite", Html(), StringComparison.Ordinal);
}
