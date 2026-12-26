using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.App.ViewModels;

/// <param name="UndoneText">Ce qu'il en est de l'annulation quand elle n'est pas proposée ; <c>null</c> si la question ne se pose pas.</param>
public sealed record HistoryRow(HistoryEntry Entry, string Time, string OutcomeText, BadgeTone Tone, string? Freed, bool CanUndo, string? UndoneText)
{
    public string Title => Entry.Title;

    public string Summary => Entry.Summary;

    public IReadOnlyList<ActionIssue> Issues => Entry.Issues;
}

public sealed record HistoryDay(string Date, IReadOnlyList<HistoryRow> Rows);

public sealed partial class HistoryViewModel : ScreenViewModel
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly IHistoryStore _history;
    private readonly IUndoService _undo;
    private readonly IMoveService _moves;
    private readonly IBeforeAfterReport _report;
    private readonly ReportSaver _saver;
    private readonly IDialogService _dialogs;
    private readonly ILocalLog _log;
    private readonly TimeProvider _time;
    private IReadOnlyList<HistoryEntry> _entries = [];

    public HistoryViewModel(
        IHistoryStore history,
        IUndoService undo,
        IMoveService moves,
        IBeforeAfterReport report,
        ReportSaver saver,
        IDialogService dialogs,
        ILocalLog log,
        TimeProvider? time = null)
    {
        _history = history;
        _undo = undo;
        _moves = moves;
        _report = report;
        _saver = saver;
        _dialogs = dialogs;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    public override string Title => "Historique";

    public override string Description => "Tout ce que PC Optimizer a fait sur ce PC, avec le résultat mesuré.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDays))]
    public partial IReadOnlyList<HistoryDay> Days { get; private set; } = [];

    public bool HasDays => Days.Count > 0;

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Fichier illisible : dit clairement, car une liste vide ferait croire que rien n'a été fait.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? ReadAlert { get; private set; }

    public override Task ActivateAsync() => RefreshAsync();

    [RelayCommand]
    private Task ExportAsync()
    {
        var entries = _entries;
        if (entries.Count == 0)
        {
            return Task.CompletedTask;
        }

        var today = _time.GetUtcNow().ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return _saver.SaveAsync(
            $"Bilan PC Optimizer {today}.html",
            ReportSaver.HtmlFilter,
            () => _report.ToHtml(entries, entries.Min(e => e.Date)),
            notice => Notice = notice);
    }

    [RelayCommand]
    private async Task UndoAsync(HistoryRow? row)
    {
        if (row is not { CanUndo: true })
        {
            return;
        }

        Notice = null;
        try
        {
            var simulation = await _undo.SimulateAsync(row.Entry, CancellationToken.None);
            var started = false;
            await _dialogs.ShowRecapAsync(RecapRequest.Create(simulation, "Annuler cette action", _undo.ExecuteAsync), () => started = true);
            if (started)
            {
                await RefreshAsync();
            }
        }
        catch (Exception e)
        {
            _log.Error("Annulation d'une action", e);
            ShowNotice(NoticeKind.Warning, "L'annulation n'a pas pu être préparée. Rien n'a été modifié.");
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            _entries = await Task.Run(_history.Load);
            ReadAlert = null;
        }
        catch (Exception e)
        {
            _log.Error("Lecture de l'historique", e);
            _entries = [];
            Days = [];
            IsEmpty = false;
            PrimaryAction = null;
            ReadAlert = new NoticeViewModel(
                NoticeKind.Warning,
                "L'historique existe mais n'a pas pu être lu. Il n'a pas été modifié. Fermez les programmes qui pourraient l'utiliser, puis revenez sur cet écran.");
            return;
        }

        var reversible = await ReadReversibleMovesAsync();
        var today = _time.GetUtcNow().ToLocalTime().Date;
        Days =
        [
            .. _entries
                .GroupBy(e => e.Date.ToLocalTime().Date)
                .OrderByDescending(g => g.Key)
                .Select(g => new HistoryDay(DayText(g.Key, today), [.. g.OrderByDescending(e => e.Date).Select(e => Row(e, reversible))])),
        ];
        IsEmpty = _entries.Count == 0;
        PrimaryAction = _entries.Count == 0 ? null : new PrimaryAction("Exporter le bilan", ExportCommand, "Export");
    }

    /// <summary>
    /// Un déplacement confirmé garde sa ligne d'historique, mais ses originaux n'existent plus : seul son journal dit si
    /// le retour est encore possible.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> ReadReversibleMovesAsync()
    {
        try
        {
            var jobs = await _moves.ListOpenJobsAsync(CancellationToken.None);
            return jobs.Where(j => j is { CanRollBack: true, Problem: null }).Select(j => j.Id).ToHashSet();
        }
        catch (Exception e)
        {
            // Dans le doute, ne pas proposer un retour qui serait refusé.
            _log.Error("Lecture des déplacements en cours", e);
            return new HashSet<Guid>();
        }
    }

    private HistoryRow Row(HistoryEntry entry, IReadOnlySet<Guid> reversibleMoves)
    {
        var canUndo = _undo.CanUndo(entry)
            && (entry.Undo is not { Kind: UndoKind.MoveRollback } move || (UndoPayloads.ReadMove(move) is { } job && reversibleMoves.Contains(job)));
        var (outcome, tone) = OutcomeTexts.Describe(entry.Outcome);
        return new HistoryRow(
            entry,
            entry.Date.ToLocalTime().ToString("HH:mm", French),
            outcome,
            tone,
            FreedText(entry),
            canUndo,
            canUndo ? null : DescribeUndo(entry));
    }

    /// <summary>Déjà dit dans la phrase : ne pas afficher deux fois la même mesure, ni deux arrondis différents.</summary>
    private static string? FreedText(HistoryEntry entry) =>
        entry.FreedBytes is > 0 && !entry.Summary.Contains("libéré", StringComparison.OrdinalIgnoreCase)
            ? $"{Format.Size(entry.FreedBytes)} libérés"
            : null;

    private static string? DescribeUndo(HistoryEntry entry) => entry switch
    {
        { UndoneAt: { } date } => $"Annulé le {Format.DateTime(date)}",
        { Outcome: ActionOutcome.Failed or ActionOutcome.Cancelled } => null,
        { Kind: HistoryKind.Undo or HistoryKind.RestorePoint or HistoryKind.MoveRolledBack } => null,
        _ => "Définitif",
    };

    private static string DayText(DateTime day, DateTime today) => (today - day).Days switch
    {
        0 => "Aujourd'hui",
        1 => "Hier",
        _ => char.ToUpper(day.ToString("dddd d MMMM yyyy", French)[0], French) + day.ToString("dddd d MMMM yyyy", French)[1..],
    };
}
