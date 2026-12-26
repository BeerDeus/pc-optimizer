using PcOptimizer.Core.Diagnostics.Rules;

namespace PcOptimizer.Core.Diagnostics;

/// <summary>
/// Applique les règles une par une, puis formule une conclusion. Pas de score : des causes classées par impact,
/// chacune avec ses mesures.
/// </summary>
public sealed class VerdictEngine : IVerdictEngine
{
    /// <summary>Parmi place sur C:, mémoire et disque de Windows : en dessous, on refuse de conclure.</summary>
    private const int MinimumEssentials = 2;

    // L'ordre départage les causes de même impact : les données d'abord, puis ce qui ralentit le plus.
    private static readonly IVerdictRule[] Rules =
    [
        new DiskFailureRule(),
        new SystemOnHddRule(),
        new MemoryRule(),
        new SystemVolumeFullRule(),
        new ProcessorTemperatureRule(),
        new DiskTemperatureRule(),
        new WeakProcessorRule(),
        new DiskWearRule(),
        new StartupRule(),
        new PowerPlanRule(),
        new RestartRule(),
        new BusyProcessorRule(),
        new Windows10SupportRule(),
        new OtherVolumeFullRule(),
    ];

    public Verdict Evaluate(DiagnosticSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // OrderBy est stable : à impact égal, l'ordre des règles est conservé.
        var findings = Rules.SelectMany(r => r.Evaluate(snapshot)).OrderBy(f => f.Impact).ToList();
        var important = findings.Where(f => f.Impact <= Impact.Medium).ToList();
        var main = important.FirstOrDefault();
        var missing = MissingEssentials(snapshot, out var known);
        var state = main switch
        {
            { Impact: Impact.Critical } => OverallState.Urgent,
            not null => OverallState.NeedsAttention,
            null when known < MinimumEssentials => OverallState.Unknown,
            null => OverallState.Good,
        };

        return new Verdict
        {
            State = state,
            Headline = Headline(state, important.Count),
            Summary = Summary(state, main, findings.Count - important.Count, missing),
            Findings = findings,
            MainCauseIsHardware = main?.Kind == FindingKind.Hardware,
        };
    }

    private static string Headline(OverallState state, int count) => state switch
    {
        OverallState.Urgent => "Sauvegardez vos fichiers maintenant",
        OverallState.NeedsAttention => count == 1 ? "1 point à regarder" : $"{count} points à regarder",
        OverallState.Unknown => "Impossible de conclure pour l'instant",
        _ => "Votre PC va bien",
    };

    private static string Summary(OverallState state, Finding? main, int remarks, IReadOnlyList<string> missing)
    {
        var text = state switch
        {
            OverallState.Unknown => "Trop peu d'informations ont pu être lues sur ce PC pour dire s'il va bien ou non.",
            OverallState.Good when remarks > 0 => "Aucun problème important n'a été trouvé. Les remarques ci-dessous sont sans gravité.",
            OverallState.Good => "Aucun problème n'a été trouvé dans les mesures effectuées.",
            _ when main?.Kind == FindingKind.Hardware =>
                $"La cause principale est matérielle : {LowerFirst(main.Title)}. Aucun logiciel, y compris celui-ci, ne peut la corriger.",
            _ => $"Le plus important : {LowerFirst(main?.Title ?? string.Empty)}.",
        };

        return missing.Count == 0
            ? text
            : $"{text} Nous n'avons pas pu lire {Facts.Join(missing)} : ce résultat n'en tient pas compte.";
    }

    /// <summary>« Le disque… » devient « le disque… », mais « Windows », « Chrome » ou « RAM » gardent leur majuscule.</summary>
    private static string LowerFirst(string title)
    {
        string[] articles = ["Le ", "La ", "Ce ", "Aucun "];
        return articles.Any(a => title.StartsWith(a, StringComparison.Ordinal)) ? char.ToLowerInvariant(title[0]) + title[1..] : title;
    }

    private static List<string> MissingEssentials(DiagnosticSnapshot snapshot, out int known)
    {
        var disks = snapshot.SystemVolume is { } volume ? Facts.DisksOf(snapshot, volume).ToList() : [];
        var space = Facts.Space(snapshot.SystemVolume) is not null;
        var memory = Facts.Memory(snapshot.Memory) is not null;
        var media = disks.Count > 0 && disks.All(d => d.Media != MediaKind.Unknown);
        var health = disks.Count > 0 && disks.All(d => d.Health.State != HealthState.Unknown || d.Health.PredictsFailure is not null);
        known = (space ? 1 : 0) + (memory ? 1 : 0) + (media || health ? 1 : 0);

        var missing = new List<string>();
        Add(space, "l'espace libre du disque de Windows");
        Add(memory, "l'occupation de la mémoire");
        Add(media, "le type du disque de Windows");
        Add(health, "l'état de santé du disque de Windows");
        return missing;

        void Add(bool isKnown, string label)
        {
            if (!isKnown)
            {
                missing.Add(label);
            }
        }
    }
}
