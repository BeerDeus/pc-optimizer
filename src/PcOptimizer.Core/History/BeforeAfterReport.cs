using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.Core.History;

/// <summary>Rapport avant/après, reconstruit depuis l'historique. N'affiche que des valeurs réellement mesurées.</summary>
public sealed class BeforeAfterReport(PersonalDataScrubber scrubber, TimeProvider? time = null) : IBeforeAfterReport
{
    private readonly PersonalDataScrubber _scrubber = scrubber ?? throw new ArgumentNullException(nameof(scrubber));
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string ToHtml(IReadOnlyList<HistoryEntry> entries, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(entries);

        // Une action annulée avant d'avoir commencé n'a rien changé : elle n'a pas sa place dans un bilan.
        var actions = entries
            .Where(e => e.Date >= since && e.Outcome != ActionOutcome.Cancelled)
            .OrderBy(e => e.Date)
            .ToList();
        var html = new HtmlReportBuilder().Header(
            "Rapport avant / après",
            $"PC Optimizer, du {Format.DateTime(since)} au {Format.DateTime(_time.GetUtcNow())}");
        html.Section("Espace libéré", () => WriteFreed(html, actions));
        html.Section("Espace libre par disque", () => WriteVolumes(html, actions));
        html.Section("Ce qui a été fait", () => WriteActions(html, actions));
        return html.Build(
            "Rapport avant / après - PC Optimizer",
            "Ce rapport ne contient ni votre nom, ni celui du PC, ni l'emplacement de vos fichiers. Il a été créé sur ce PC, sans aucun envoi.");
    }

    private static void WriteFreed(HtmlReportBuilder html, List<HistoryEntry> actions)
    {
        if (actions.Count == 0)
        {
            html.Paragraph("Aucune action n'a été faite pendant cette période.");
            return;
        }

        // Une action annulée depuis n'apporte plus rien : la compter gonflerait le résultat.
        var kept = actions.Where(e => e.UndoneAt is null && e.Kind != HistoryKind.Undo).ToList();
        var measured = kept.Where(e => e.FreedBytes is not null).ToList();
        html.Display(measured.Count == 0 ? Format.Unknown : Format.Size(measured.Sum(e => e.FreedBytes!.Value)));
        html.Paragraph("Espace réellement libéré, mesuré après chaque action et non estimé.", muted: true);
        var unmeasured = kept.Count(e => e.FreedBytes is null && e.Outcome != ActionOutcome.Failed && FreesSpace(e.Kind));
        if (unmeasured > 0)
        {
            html.Paragraph(unmeasured == 1
                ? "Pour 1 action, l'espace libéré n'a pas pu être mesuré : elle n'est pas comptée."
                : $"Pour {unmeasured} actions, l'espace libéré n'a pas pu être mesuré : elles ne sont pas comptées.");
        }
    }

    private static bool FreesSpace(HistoryKind kind) =>
        kind is HistoryKind.Cleanup or HistoryKind.Hibernation or HistoryKind.MoveFinalized;

    private void WriteVolumes(HtmlReportBuilder html, List<HistoryEntry> actions)
    {
        var drives = actions
            .SelectMany(e => (e.FreeBefore?.Keys ?? []).Concat(e.FreeAfter?.Keys ?? []))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (drives.Count == 0)
        {
            html.Paragraph("L'espace libre n'a pas été mesuré pendant cette période : inconnu.");
            return;
        }

        html.Table(
            "Première mesure avant une action, dernière mesure après une action",
            ["Disque", new("Avant", true), new("Après", true), new("Différence", true)],
            drives.Select(drive =>
            {
                var before = actions.Select(e => Find(e.FreeBefore, drive)).FirstOrDefault(v => v is not null);
                var after = actions.Select(e => Find(e.FreeAfter, drive)).LastOrDefault(v => v is not null);
                return new HtmlCell[]
                {
                    DriveName(drive),
                    new(Format.Size(before), true),
                    new(Format.Size(after), true),
                    new(Difference(before, after), true),
                };
            }));
        html.Paragraph("La différence tient compte de tout ce qui s'est passé sur le PC, pas seulement de PC Optimizer.", muted: true);
    }

    private static long? Find(IReadOnlyDictionary<string, long>? values, string drive) =>
        values?.Where(p => string.Equals(p.Key, drive, StringComparison.OrdinalIgnoreCase)).Select(p => (long?)p.Value).FirstOrDefault();

    private static string Difference(long? before, long? after) => (after - before) switch
    {
        null => Format.Unknown,
        > 0 and var gain => "+" + Format.Size(gain),
        var change => Format.Size(change),
    };

    /// <summary>« C:\ » devient « C: ». Un volume monté dans un dossier serait un emplacement : il n'est pas nommé.</summary>
    private static string DriveName(string root)
    {
        var trimmed = root.TrimEnd('\\', '/');
        return trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' ? trimmed.ToUpperInvariant() : "Autre disque";
    }

    private void WriteActions(HtmlReportBuilder html, List<HistoryEntry> actions)
    {
        if (actions.Count == 0)
        {
            html.Paragraph("Rien à afficher.");
            return;
        }

        html.Table(
            "De la plus ancienne à la plus récente",
            ["Action", "Date", "Type", "Résultat", new("Espace libéré", true)],
            actions.Select(e => new HtmlCell[]
            {
                _scrubber.ScrubSentence(e.Title),
                Format.DateTime(e.Date),
                ReportLabels.History(e.Kind),
                Result(e),
                new(e.FreedBytes is null && !FreesSpace(e.Kind) ? "sans objet" : Format.Size(e.FreedBytes), true),
            }));
        html.List([.. actions
            .Where(e => !string.IsNullOrWhiteSpace(e.Summary))
            .Select(e => $"{_scrubber.ScrubSentence(e.Title)} : {_scrubber.ScrubSentence(e.Summary)}")]);
    }

    /// <summary>Le détail des éléments ignorés contient des emplacements : seul leur nombre est donné.</summary>
    private static string Result(HistoryEntry entry)
    {
        var text = ReportLabels.Outcome(entry.Outcome);
        if (entry.Issues.Count > 0)
        {
            text += entry.Issues.Count == 1 ? ", 1 élément ignoré" : $", {Format.Count(entry.Issues.Count)} éléments ignorés";
        }

        return entry.UndoneAt is null ? text : text + ", puis annulé";
    }
}
