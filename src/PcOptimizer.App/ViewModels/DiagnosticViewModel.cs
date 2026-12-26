using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.App.ViewModels;

public sealed record FactRow(string Label, string Value, string? Hint = null);

public sealed record DiskRow(string Name, string Description, string Contents, string HealthText, BadgeTone HealthTone, string? Measures);

public sealed record ProcessRow(string Name, string? Instances, string Cpu, string Memory, string Disk);

public sealed record StartupRow(string Name, string Publisher, string State, bool IsEnabled);

/// <param name="OpenLabel"><c>null</c> = pas de bouton.</param>
public sealed record FindingItem(Finding Finding, string? OpenLabel);

public sealed partial class DiagnosticViewModel : ScreenViewModel
{
    private const int MaxProcesses = 8;
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly DiagnosticSession _session;
    private readonly IReportExporter _exporter;
    private readonly IElevatedClient _elevated;
    private readonly IFileDialogs _dialogs;
    private readonly IShellOpener _opener;
    private readonly INavigationService _navigation;
    private readonly ILocalLog _log;

    public DiagnosticViewModel(
        DiagnosticSession session,
        IReportExporter exporter,
        IElevatedClient elevated,
        IFileDialogs dialogs,
        IShellOpener opener,
        INavigationService navigation,
        ILocalLog log)
    {
        _session = session;
        _exporter = exporter;
        _elevated = elevated;
        _dialogs = dialogs;
        _opener = opener;
        _navigation = navigation;
        _log = log;
        _session.Changed += (_, _) => ShowResult();
        _session.Operations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperationHost.IsRunning))
            {
                UpdateState();
            }
        };
        ShowResult();
        UpdateState();
    }

    public override string Title => "Diagnostic";

    public override string Description => "Ce qui ralentit ou menace votre PC, du plus important au moins important. Lecture seule.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyCanExecuteChangedFor(nameof(ReadMoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportHtmlCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportJsonCommand))]
    public partial bool HasResult { get; private set; }

    public bool ShowEmptyState => !HasResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadMoreCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string EmptyTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = string.Empty;

    /// <summary>Dit en premier, sans détour, que le problème n'est pas logiciel.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? HardwareNotice { get; private set; }

    [ObservableProperty]
    public partial string Headline { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string TakenAtText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<FindingItem> Findings { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<FactRow> Facts { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DiskRow> Disks { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ProcessRow> Processes { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<StartupRow> StartupItems { get; private set; } = [];

    [ObservableProperty]
    public partial string StartupSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnavailable))]
    public partial IReadOnlyList<string> Unavailable { get; private set; } = [];

    public bool HasUnavailable => Unavailable.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadMoreCommand))]
    public partial bool CanOfferDeepRead { get; private set; }

    public string ReadMoreHint => _elevated.IsElevated
        ? "Lit l'usure détaillée des disques et la température du processeur. Rien n'est modifié."
        : "Lit l'usure détaillée des disques et la température du processeur. Il faut l'accord administrateur de Windows. Rien n'est modifié.";

    [RelayCommand]
    private void Open(FindingItem? item)
    {
        if (item is not null && ScreenCatalog.FromSuggestion(item.Finding.Screen) is { } screen)
        {
            _navigation.Navigate(screen);
        }
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        Notice = null;
        var result = await _session.AnalyzeAsync();
        if (result.Status == OperationStatus.Cancelled)
        {
            ShowNotice(
                NoticeKind.Information,
                HasResult
                    ? "Analyse annulée. Les résultats affichés sont ceux de l'analyse précédente."
                    : "Analyse annulée. Rien n'a été modifié sur votre PC.");
        }
        else if (result.Status == OperationStatus.Failed)
        {
            ShowNotice(NoticeKind.Warning, "L'analyse s'est arrêtée à cause d'une erreur. Rien n'a été modifié : vous pouvez la relancer.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanReadMore))]
    private async Task ReadMoreAsync()
    {
        Notice = null;
        var (operation, status) = await _session.ReadMoreAsync();
        if (operation.Status == OperationStatus.Busy)
        {
            return;
        }

        if (operation.Status == OperationStatus.Cancelled || status == ElevatedStatus.Cancelled)
        {
            ShowNotice(NoticeKind.Information, "Lecture annulée. Les informations déjà lues restent affichées.");
        }
        else if (status == ElevatedStatus.Declined)
        {
            ShowNotice(NoticeKind.Information, "L'accord administrateur n'a pas été donné. Rien n'a changé : les informations déjà lues restent affichées.");
        }
        else if (operation.Status == OperationStatus.Failed || status == ElevatedStatus.Failed)
        {
            ShowNotice(NoticeKind.Warning, "Les mesures détaillées n'ont pas pu être lues. Rien n'a été modifié et les informations déjà lues restent affichées.");
        }
        else
        {
            ShowNotice(
                NoticeKind.Success,
                status == ElevatedStatus.Partial
                    ? "Une partie des mesures détaillées a été ajoutée. Les autres restent inconnues."
                    : "Les mesures détaillées ont été ajoutées au diagnostic.");
        }
    }

    private bool CanReadMore() => HasResult && !IsBusy && CanOfferDeepRead;

    [RelayCommand(CanExecute = nameof(HasResult))]
    private Task ExportHtmlAsync() =>
        ExportAsync("html", "Page web (*.html)|*.html", _exporter.ToHtml);

    [RelayCommand(CanExecute = nameof(HasResult))]
    private Task ExportJsonAsync() =>
        ExportAsync("json", "Données JSON (*.json)|*.json", _exporter.ToJson);

    private async Task ExportAsync(string extension, string filter, Func<DiagnosticSnapshot, Verdict, string> render)
    {
        if (_session.Latest is not { } latest)
        {
            return;
        }

        var date = latest.Snapshot.TakenAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_dialogs.PickSavePath("Enregistrer le rapport", $"Diagnostic PC {date}.{extension}", filter) is not { } path)
        {
            return;
        }

        Notice = null;
        try
        {
            var content = await Task.Run(() => render(latest.Snapshot, latest.Verdict));
            var written = await ReportWriter.WriteAsync(path, content, CancellationToken.None);
            ShowNotice(NoticeKind.Success, $"Rapport enregistré : {written}", "Ouvrir l'emplacement", () => _ = OpenLocationAsync(written));
        }
        catch (Exception e)
        {
            _log.Error("Export du rapport", e);
            ShowNotice(
                NoticeKind.Warning,
                "Le rapport n'a pas pu être enregistré à cet emplacement. Choisissez un autre dossier, par exemple Documents.");
        }
    }

    private async Task OpenLocationAsync(string path)
    {
        var shown = false;
        try
        {
            shown = await _opener.ShowInExplorer(path);
        }
        catch (Exception e)
        {
            _log.Error("Ouverture de l'emplacement", e);
        }

        if (!shown)
        {
            ShowNotice(NoticeKind.Warning, $"L'Explorateur n'a pas pu s'ouvrir. Votre rapport est bien enregistré : {path}");
        }
    }

    private void UpdateState()
    {
        IsBusy = _session.Operations.IsRunning;
        PrimaryAction = IsBusy
            ? null
            : new PrimaryAction(HasResult ? "Analyser à nouveau" : "Analyser mon PC", AnalyzeCommand, HasResult ? "Refresh" : "Analyze");
        EmptyTitle = IsBusy ? "Analyse en cours" : "Votre PC n'a pas encore été analysé";
        EmptyText = IsBusy
            ? "Les résultats s'afficheront ici. Vous pouvez continuer à utiliser votre PC : rien n'est modifié."
            : "L'analyse regarde l'état de vos disques, la mémoire, le processeur, les programmes ouverts et ceux qui se lancent "
              + "au démarrage. Elle ne modifie rien et aucune information ne quitte ce PC.";
    }

    private void ShowResult()
    {
        if (_session.Latest is not { } latest)
        {
            return;
        }

        var (snapshot, verdict) = latest;
        Headline = verdict.Headline;
        Summary = verdict.Summary;
        TakenAtText = $"Analyse du {Format.DateTime(snapshot.TakenAt)}";
        HardwareNotice = verdict.MainCauseIsHardware
            ? new NoticeViewModel(
                NoticeKind.Warning,
                "La cause principale est matérielle. Aucun logiciel, y compris celui-ci, ne peut la corriger.")
            : null;
        Findings = [.. verdict.Findings.Select(f => new FindingItem(f, OpenLabelFor(f)))];
        Facts = BuildFacts(snapshot);
        Disks = BuildDisks(snapshot);
        Processes = BuildProcesses(snapshot);
        (StartupItems, StartupSummary) = BuildStartup(snapshot.StartupEntries);
        Unavailable = snapshot.Unavailable;
        CanOfferDeepRead = !snapshot.IncludesDeepData;
        HasResult = true;
        UpdateState();
    }

    private string? OpenLabelFor(Finding finding) =>
        ScreenCatalog.FromSuggestion(finding.Screen) is { } screen and not ScreenId.Diagnostic && _navigation.CanNavigate(screen)
            ? ScreenCatalog.Get(screen).OpenLabel
            : null;

    private static List<FactRow> BuildFacts(DiagnosticSnapshot snapshot)
    {
        var (os, cpu, memory) = (snapshot.Os, snapshot.Cpu, snapshot.Memory);
        var facts = new List<FactRow>
        {
            new("Windows", JoinOrUnknown(" ", os.Name, os.DisplayVersion), os.Build is { } build
                ? $"Version interne {build}{(os.Revision is { } revision ? $".{revision}" : string.Empty)}"
                : null),
            new(
                "Dernier vrai démarrage",
                os.Uptime is null ? DiagnosticTexts.Unknown : $"Il y a {Format.Duration(os.Uptime)}",
                os.FastStartupEnabled == true
                    ? "Le démarrage rapide est actif : seul « Redémarrer » remet Windows à neuf, pas « Arrêter »."
                    : null),
        };
        if (os.RebootPending == true)
        {
            facts.Add(new("Mises à jour", "Un redémarrage est attendu", "Windows termine une installation au prochain redémarrage."));
        }

        facts.Add(new("Processeur", DiagnosticTexts.Standalone(Format.Text(cpu.Name)), JoinOrNull(
            cpu.PhysicalCores is { } cores ? DiagnosticTexts.Plural(cores, "cœur", "cœurs") : null,
            cpu.Load is not null ? $"utilisé à {Format.Percent(cpu.Load)} pendant la mesure" : null,
            cpu.TemperatureCelsius is null ? "température inconnue" : $"température : {Format.Temperature(cpu.TemperatureCelsius)}")));
        facts.Add(new("Mémoire", JoinOrUnknown(" ", memory.TotalBytes is null ? null : Format.Size(memory.TotalBytes), memory.Type), JoinOrNull(
            memory.UsedRatio is not null ? $"utilisée à {Format.Percent(memory.UsedRatio)}" : null,
            memory.ModuleCount is { } modules
                ? DiagnosticTexts.Plural(modules, "barrette", "barrettes")
                  + (memory.SlotCount is { } slots && slots >= modules ? $" sur {DiagnosticTexts.Plural(slots, "emplacement", "emplacements")}" : string.Empty)
                : null)));
        if (snapshot.Gpus.Count == 0)
        {
            facts.Add(new("Carte graphique", DiagnosticTexts.Unknown));
        }

        facts.AddRange(snapshot.Gpus.Select((gpu, i) => new FactRow(
            snapshot.Gpus.Count == 1 ? "Carte graphique" : $"Carte graphique {i + 1}",
            gpu.Name,
            JoinOrNull(
                gpu.DedicatedMemoryBytes is > 0 ? $"{Format.Size(gpu.DedicatedMemoryBytes)} de mémoire" : null,
                gpu.DriverVersion is null ? null : $"pilote {gpu.DriverVersion}",
                gpu.DriverDate is null ? null : $"du {Format.Date(gpu.DriverDate)}"))));
        if (!string.IsNullOrWhiteSpace(os.PowerPlan))
        {
            facts.Add(new("Alimentation", os.PowerPlan.Trim()));
        }

        return facts;
    }

    private static List<DiskRow> BuildDisks(DiagnosticSnapshot snapshot)
    {
        var rows = snapshot.Disks.OrderBy(d => d.Number).Select(disk =>
        {
            var (healthText, tone) = DiagnosticTexts.Health(disk.Health.State);
            var spaces = snapshot.Volumes
                .Where(v => v.DiskNumbers.Contains(disk.Number))
                .Select(SpaceOf)
                .ToList();
            var health = disk.Health;
            return new DiskRow(
                disk.Model is { Length: > 0 } model ? model.Trim() : $"Disque {disk.Number + 1}",
                string.Join(", ", new[] { DiagnosticTexts.Media(disk.Media), DiagnosticTexts.Bus(disk.Bus), disk.SizeBytes is null ? null : Format.Size(disk.SizeBytes) }.OfType<string>()),
                spaces.Count > 0 ? string.Join("\n", spaces) : DiagnosticTexts.Letters(disk.DriveLetters),
                healthText,
                tone,
                JoinOrNull(
                    health.TemperatureCelsius is null ? null : Format.Temperature(health.TemperatureCelsius),
                    health.WearPercent is { } wear ? $"usure : {wear.ToString(French)}\u00A0%" : null,
                    health.PowerOnHours is { } hours ? $"{DiagnosticTexts.Plural(hours, "heure", "heures")} de marche" : null,
                    health.ReallocatedSectors is > 0 and { } moved ? DiagnosticTexts.Plural(moved, "zone abîmée remplacée", "zones abîmées remplacées") : null,
                    health.PendingSectors is > 0 and { } pending ? DiagnosticTexts.Plural(pending, "zone illisible", "zones illisibles") : null,
                    health.UncorrectableErrors is > 0 and { } errors ? DiagnosticTexts.Plural(errors, "erreur non corrigée", "erreurs non corrigées") : null));
        });
        var orphans = snapshot.Volumes
            .Where(v => v.DiskNumbers.Count == 0 && v.TotalBytes is > 0 && v.Kind is VolumeKind.Fixed or VolumeKind.Removable)
            .Select(v => new DiskRow($"Disque {GaugeModel.DriveName(v)}", "Appareil inconnu", SpaceOf(v), DiagnosticTexts.Health(HealthState.Unknown).Text, BadgeTone.Neutral, null));
        return [.. rows, .. orphans];
    }

    private static string SpaceOf(VolumeInfo volume)
    {
        var gauge = GaugeModel.FromVolume(volume);
        return gauge.IsKnown
            ? $"{GaugeModel.DriveName(volume)} {gauge.FreeText} {gauge.TotalText}"
            : $"{GaugeModel.DriveName(volume)} taille inconnue";
    }

    private static List<ProcessRow> BuildProcesses(DiagnosticSnapshot snapshot)
    {
        var totalMemory = snapshot.Memory.TotalBytes;
        return
        [
            .. snapshot.Processes
                .OrderByDescending(p => Math.Max(p.CpuLoad ?? 0, totalMemory is > 0 ? (double)(p.MemoryBytes ?? 0) / totalMemory.Value : 0))
                .ThenByDescending(p => p.MemoryBytes ?? 0)
                .Take(MaxProcesses)
                .Select(p => new ProcessRow(
                    string.IsNullOrWhiteSpace(p.DisplayName) ? p.Name : p.DisplayName.Trim(),
                    p.InstanceCount > 1 ? $"{Format.Count(p.InstanceCount)} processus" : null,
                    DiagnosticTexts.Standalone(Format.Percent(p.CpuLoad)),
                    DiagnosticTexts.Standalone(Format.Size(p.MemoryBytes)),
                    p.DiskBytesPerSecond is null ? DiagnosticTexts.Unknown : $"{Format.Size(p.DiskBytesPerSecond)}/s")),
        ];
    }

    private static (IReadOnlyList<StartupRow> Rows, string Summary) BuildStartup(IReadOnlyList<StartupEntry>? entries)
    {
        if (entries is null)
        {
            return ([], "La liste des programmes au démarrage n'a pas pu être lue.");
        }

        if (entries.Count == 0)
        {
            return ([], "Aucun programme ne se lance avec Windows.");
        }

        var enabled = entries.Count(e => e.IsEnabled);
        var rows = entries
            .OrderByDescending(e => e.IsEnabled)
            .ThenBy(e => e.Name, StringComparer.Create(French, ignoreCase: true))
            .Select(e => new StartupRow(
                e.Name,
                string.IsNullOrWhiteSpace(e.Publisher) ? "Éditeur inconnu" : e.Publisher.Trim(),
                (e.IsEnabled ? "Activé" : "Désactivé") + (e.TargetMissing == true ? ", programme introuvable" : string.Empty),
                e.IsEnabled))
            .ToList();
        return (rows, enabled switch
        {
            0 => "Aucun programme activé",
            1 => $"1 programme activé sur {entries.Count}",
            _ => $"{enabled} programmes activés sur {entries.Count}",
        });
    }

    private static string JoinOrUnknown(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : DiagnosticTexts.Unknown;

    /// <summary>Sous-texte en une ligne : « 6 cœurs, utilisé à 34 % ». La première lettre prend une majuscule.</summary>
    private static string? JoinOrNull(params string?[] parts) =>
        string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text
            ? char.ToUpper(text[0], French) + text[1..]
            : null;
}
