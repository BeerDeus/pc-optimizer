using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics;

/// <summary>
/// Rapport à partager sans crainte. Deux barrières : seuls les champs de <see cref="ReportModel"/> sont copiés,
/// puis tout texte passe par <see cref="PersonalDataScrubber"/>.
/// </summary>
public sealed class ReportExporter(PersonalDataScrubber scrubber) : IReportExporter
{
    private const int MaximumPrograms = 15;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),

        // Une charge « NaN » lue d'un compteur défaillant ne doit pas empêcher l'export.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly PersonalDataScrubber _scrubber = scrubber ?? throw new ArgumentNullException(nameof(scrubber));

    public string ToJson(DiagnosticSnapshot snapshot, Verdict verdict) =>
        JsonSerializer.Serialize(CreateModel(snapshot, verdict), JsonOptions);

    public string ToHtml(DiagnosticSnapshot snapshot, Verdict verdict)
    {
        var report = CreateModel(snapshot, verdict);
        var html = new HtmlReportBuilder()
            .Header("Rapport de diagnostic", $"PC Optimizer, le {Format.DateTime(report.TakenAt)}");
        html.Section("Résultat", () => WriteVerdict(html, report.Verdict));
        html.Section("Disques", () => WriteDisks(html, report));
        html.Section("Matériel et Windows", () => WriteHardware(html, report));
        html.Section("Programmes ouverts pendant l'analyse", () => WritePrograms(html, report));
        html.Section("Programmes au démarrage", () => WriteStartup(html, report));
        if (report.Unavailable.Count > 0)
        {
            html.Section("Ce qui n'a pas pu être lu", () => html.List(report.Unavailable));
        }

        return html.Build(
            "Rapport de diagnostic - PC Optimizer",
            "Ce rapport ne contient ni votre nom, ni celui du PC, ni l'emplacement de vos fichiers. Il a été créé sur ce PC, sans aucun envoi.");
    }

    internal ReportModel CreateModel(DiagnosticSnapshot snapshot, Verdict verdict)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(verdict);
        return new ReportModel
        {
            TakenAt = snapshot.TakenAt.ToUniversalTime(),
            Verdict = new(
                verdict.State,
                Sentence(verdict.Headline),
                Sentence(verdict.Summary),
                verdict.MainCauseIsHardware,
                [.. verdict.Findings.Select(f => new ReportFinding(
                    Sentence(f.Id),
                    f.Impact,
                    f.Kind,
                    Sentence(f.Title),
                    Sentence(f.Explanation),
                    f.Recommendation is null ? null : Sentence(f.Recommendation),
                    [.. f.Evidence.Select(Sentence)]))]),
            System = new(
                CleanOrNull(snapshot.Os.Name),
                CleanOrNull(snapshot.Os.DisplayVersion),
                snapshot.Os.Build,
                snapshot.Os.Revision,
                snapshot.Os.Is64Bit,
                snapshot.Os.Uptime is { } uptime ? (long)uptime.TotalSeconds : null,
                snapshot.Os.FastStartupEnabled,
                snapshot.Os.RebootPending,
                snapshot.Os.IsLaptop,
                CleanOrNull(snapshot.Os.PowerPlan)),
            Processor = new(
                CleanOrNull(snapshot.Cpu.Name),
                snapshot.Cpu.PhysicalCores,
                snapshot.Cpu.LogicalCores,
                snapshot.Cpu.MaxMegahertz,
                snapshot.Cpu.Load,
                snapshot.Cpu.TemperatureCelsius),
            Memory = new(
                snapshot.Memory.TotalBytes,
                snapshot.Memory.AvailableBytes,
                snapshot.Memory.CommitUsedBytes,
                snapshot.Memory.CommitLimitBytes,
                snapshot.Memory.SpeedMegahertz,
                CleanOrNull(snapshot.Memory.Type),
                snapshot.Memory.ModuleCount,
                snapshot.Memory.SlotCount),
            GraphicsCards = [.. snapshot.Gpus.Select(g => new ReportGpu(
                Clean(g.Name),
                g.DedicatedMemoryBytes,
                DriverVersion(g.DriverVersion),
                g.DriverDate is { } date ? DateOnly.FromDateTime(date.DateTime) : null))],
            Disks = [.. snapshot.Disks.Select(CreateDisk)],
            Volumes = [.. snapshot.Volumes.Select(v => new ReportVolume(
                DriveLetter(v.Root),
                CleanOrNull(v.FileSystem),
                v.Kind,
                v.IsSystem,
                v.TotalBytes,
                v.FreeBytes,
                [.. v.DiskNumbers]))],
            Programs = [.. LargestPrograms(snapshot.Processes).Select(p => new ReportProcess(
                Clean(KnownProcesses.DisplayName(p)),
                p.InstanceCount,
                p.CpuLoad,
                p.MemoryBytes,
                p.DiskBytesPerSecond))],
            Startup = snapshot.StartupEntries is null
                ? null
                : [.. snapshot.StartupEntries.Select(e => new ReportStartupEntry(
                    Clean(e.Name),
                    CleanOrNull(e.Publisher),
                    e.Source,
                    e.IsEnabled,
                    e.TargetMissing,
                    e.ProtectedReason is not null))],
            IncludesDeepData = snapshot.IncludesDeepData,
            Unavailable = [.. snapshot.Unavailable.Select(Sentence)],
        };
    }

    private ReportDisk CreateDisk(PhysicalDisk disk) => new(
        disk.Number,
        CleanOrNull(disk.Model),
        disk.Media,
        disk.Bus,
        disk.SizeBytes,
        disk.IsRemovable,
        [.. disk.DriveLetters.Select(DriveLetter).OfType<string>()],
        disk.Health.State,
        disk.Health.PredictsFailure,
        disk.Health.TemperatureCelsius,
        disk.Health.WearPercent,
        disk.Health.SparePercent,
        disk.Health.PowerOnHours,
        disk.Health.ReallocatedSectors,
        disk.Health.PendingSectors,
        disk.Health.UncorrectableErrors);

    /// <summary>Les plus gros en mémoire, plus les plus actifs, même petits.</summary>
    private static IEnumerable<ProcessUsage> LargestPrograms(IReadOnlyList<ProcessUsage> processes) =>
        processes.OrderByDescending(p => p.MemoryBytes ?? -1).Take(MaximumPrograms)
            .Union(processes.Where(p => p.CpuLoad >= 0.05))
            .OrderByDescending(p => p.MemoryBytes ?? -1);

    /// <summary>N'accepte que « C: » ou « C:\ » : toute autre valeur est un emplacement et n'est pas exportée.</summary>
    private static string? DriveLetter(string value)
    {
        var trimmed = value.TrimEnd('\\', '/');
        return trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' ? trimmed.ToUpperInvariant() : null;
    }

    /// <summary>« 31.0.15.5222 » ressemble à une adresse IP : la version est validée par sa forme au lieu d'être nettoyée.</summary>
    private static string? DriverVersion(string? value) =>
        value?.Trim() is { Length: > 0 and <= 32 } version && version.All(c => char.IsAsciiDigit(c) || c == '.') ? version : null;

    private string Clean(string value) => _scrubber.Scrub(value);

    private string? CleanOrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : _scrubber.Scrub(value.Trim());

    private string Sentence(string value) => _scrubber.ScrubSentence(value);

    private static void WriteVerdict(HtmlReportBuilder html, ReportVerdict verdict)
    {
        html.Display(verdict.Headline);
        if (verdict.MainCauseIsHardware)
        {
            html.Notice(verdict.Summary, verdict.State == OverallState.Urgent ? "bad" : "warn");
        }
        else
        {
            html.Paragraph(verdict.Summary);
        }

        foreach (var finding in verdict.Findings)
        {
            html.Finding(
                ReportLabels.Impact(finding.Impact),
                Tone(finding.Impact),
                ReportLabels.Kind(finding.Kind),
                finding.Title,
                finding.Explanation,
                finding.Recommendation,
                finding.Evidence);
        }
    }

    private static string Tone(Impact impact) => impact switch
    {
        Impact.Critical or Impact.High => "bad",
        Impact.Medium => "warn",
        _ => "info",
    };

    private static void WriteDisks(HtmlReportBuilder html, ReportModel report)
    {
        foreach (var volume in report.Volumes.Where(v => v is { TotalBytes: > 0, FreeBytes: >= 0 } && v.FreeBytes <= v.TotalBytes))
        {
            var used = 1d - ((double)volume.FreeBytes!.Value / volume.TotalBytes!.Value);
            var label = $"{Name(volume)} : {Format.Size(volume.FreeBytes)} libres sur {Format.Size(volume.TotalBytes)}";
            html.Paragraph(label);
            html.Gauge($"{Name(volume)} : {Format.Percent(used)} occupés", used);
        }

        html.Table(
            "Espace de chaque disque",
            ["Disque", "Type", "Format", new("Taille", true), new("Libre", true)],
            report.Volumes.Select(v => new HtmlCell[]
            {
                Name(v), ReportLabels.Volume(v.Kind), Format.Text(v.FileSystem),
                new(Format.Size(v.TotalBytes), true), new(Format.Size(v.FreeBytes), true),
            }));
        html.Table(
            "Disques physiques et santé",
            ["Modèle", "Technologie", "Connexion", "Disques", "État", new("Usure", true), new("Température", true), new("Taille", true)],
            report.Disks.Select(d => new HtmlCell[]
            {
                Format.Text(d.Model), ReportLabels.Media(d.Media), ReportLabels.Bus(d.Bus),
                d.DriveLetters.Count == 0 ? Format.Unknown : string.Join(", ", d.DriveLetters),
                d.PredictsFailure == true ? "panne annoncée" : ReportLabels.Health(d.Health),
                new(d.WearPercent is { } wear ? $"{wear}\u00A0%" : Format.Unknown, true),
                new(Format.Temperature(d.TemperatureCelsius), true),
                new(Format.Size(d.SizeBytes), true),
            }));

        static string Name(ReportVolume volume) => volume.Drive is null ? "Disque sans lettre" : $"Disque {volume.Drive}";
    }

    private static void WriteHardware(HtmlReportBuilder html, ReportModel report)
    {
        var (os, cpu, memory) = (report.System, report.Processor, report.Memory);
        html.Properties(
            "Matériel",
            ("Processeur", Format.Text(cpu.Name)),
            ("Cœurs (physiques / logiques)", $"{Number(cpu.PhysicalCores)} / {Number(cpu.LogicalCores)}"),
            ("Vitesse maximale annoncée", cpu.MaxMegahertz is { } mhz ? $"{Format.Count(mhz)}\u00A0MHz" : Format.Unknown),
            ("Charge pendant la mesure", Format.Percent(cpu.Load)),
            ("Température du processeur", Format.Temperature(cpu.TemperatureCelsius)),
            ("Mémoire vive", Format.Size(memory.TotalBytes)),
            ("Mémoire disponible", Format.Size(memory.AvailableBytes)),
            ("Type de mémoire", Format.Text(memory.Type)),
            ("Barrettes / emplacements", $"{Number(memory.ModuleCount)} / {Number(memory.SlotCount)}"),
            ("Carte graphique", report.GraphicsCards.Count == 0 ? Format.Unknown : string.Join(", ", report.GraphicsCards.Select(g => g.Name))));
        html.Properties(
            "Windows",
            ("Version", $"{Format.Text(os.Name)}{(os.DisplayVersion is null ? string.Empty : " " + os.DisplayVersion)}"),
            ("Build", os.Build is null ? Format.Unknown : $"{os.Build}{(os.Revision is null ? string.Empty : "." + os.Revision)}"),
            ("Dernier vrai démarrage", os.UptimeSeconds is { } seconds ? $"il y a {Format.Duration(TimeSpan.FromSeconds(seconds))}" : Format.Unknown),
            ("Démarrage rapide activé", ReportLabels.YesNo(os.FastStartupEnabled)),
            ("Redémarrage en attente", ReportLabels.YesNo(os.RebootPending)),
            ("PC portable", ReportLabels.YesNo(os.IsLaptop)),
            ("Mode d'alimentation", Format.Text(os.PowerPlan)));

        static string Number(int? value) => value is { } number ? Format.Count(number) : Format.Unknown;
    }

    private static void WritePrograms(HtmlReportBuilder html, ReportModel report)
    {
        if (report.Programs.Count == 0)
        {
            html.Paragraph("La liste des programmes ouverts n'a pas pu être lue.");
            return;
        }

        html.Table(
            "Les plus gros en mémoire",
            ["Programme", new("Mémoire", true), new("Processeur", true)],
            report.Programs.Select(p => new HtmlCell[]
            {
                p.Name, new(Format.Size(p.MemoryBytes), true), new(Format.Percent(p.CpuLoad), true),
            }));
    }

    private static void WriteStartup(HtmlReportBuilder html, ReportModel report)
    {
        if (report.Startup is not { } entries)
        {
            html.Paragraph("La liste des programmes au démarrage n'a pas pu être lue.");
            return;
        }

        if (entries.Count == 0)
        {
            html.Paragraph("Aucun programme ne se lance au démarrage.");
            return;
        }

        html.Table(
            $"{entries.Count(e => e.IsEnabled)} actifs sur {entries.Count}",
            ["Programme", "Éditeur", "Concerne", "Au démarrage"],
            entries.Select(e => new HtmlCell[]
            {
                e.Name, Format.Text(e.Publisher), ReportLabels.Startup(e.Source), e.IsEnabled ? "Activé" : "Désactivé",
            }));
    }
}
