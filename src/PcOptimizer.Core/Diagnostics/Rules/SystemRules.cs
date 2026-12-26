using System.Globalization;
using System.Text;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

internal sealed class StartupRule : IVerdictRule
{
    private const int NamedEntries = 10;

    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        // Une entrée dont le programme a disparu ne lance rien ; une entrée protégée doit rester : aucune ne compte.
        var enabled = snapshot.StartupEntries?
            .Where(e => e.IsEnabled && e.TargetMissing != true && e.ProtectedReason is null)
            .ToList();
        if (enabled is null || enabled.Count < VerdictThresholds.StartupEntriesMedium)
        {
            yield break;
        }

        yield return new Finding
        {
            Id = FindingIds.StartupMany,
            Impact = enabled.Count >= VerdictThresholds.StartupEntriesHigh ? Impact.High : Impact.Medium,
            Kind = FindingKind.Software,
            Title = $"{enabled.Count} programmes se lancent en même temps que Windows",
            Explanation = "Chacun rallonge le démarrage et garde un peu de mémoire toute la journée, même si vous ne l'utilisez pas.",
            Recommendation = "Désactivez au démarrage ceux dont vous n'avez pas besoin tout de suite. Ils restent installés, et vous pouvez revenir en arrière.",
            Evidence =
            [
                .. enabled.Take(NamedEntries).Select(e => e.Name),
                .. enabled.Count > NamedEntries ? [$"et {enabled.Count - NamedEntries} de plus"] : Array.Empty<string>(),
            ],
            Screen = SuggestedScreen.Startup,
        };
    }
}

/// <summary>Redémarrage en attente OU longue durée sans redémarrage : le remède est le même, donc une seule cause.</summary>
internal sealed class RestartRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        var os = snapshot.Os;
        var uptime = os.Uptime is { } value && value > TimeSpan.Zero ? value : (TimeSpan?)null;
        var isLong = uptime >= VerdictThresholds.LongUptime;
        var evidence = new List<string>();
        if (uptime is not null)
        {
            evidence.Add($"Dernier vrai démarrage : il y a {Format.Duration(uptime)}");
        }

        if (os.FastStartupEnabled is { } fast)
        {
            evidence.Add(fast ? "Démarrage rapide de Windows : activé" : "Démarrage rapide de Windows : désactivé");
        }

        var howTo = os.FastStartupEnabled == true
            ? "Menu Démarrer, bouton Marche/Arrêt, puis « Redémarrer ». « Arrêter » ne suffit pas : avec le démarrage rapide, Windows se met en veille profonde au lieu de repartir de zéro."
            : "Enregistrez votre travail, puis : menu Démarrer, bouton Marche/Arrêt, « Redémarrer ».";

        if (os.RebootPending == true)
        {
            yield return new Finding
            {
                Id = FindingIds.RebootPending,
                Impact = Impact.Medium,
                Kind = FindingKind.System,
                Title = "Windows attend un redémarrage",
                Explanation = "Une mise à jour ou une installation n'est pas terminée. Tant que le PC n'a pas redémarré, Windows peut être plus lent."
                    + (isLong ? $" Il fonctionne sans vrai redémarrage depuis {Format.Duration(uptime)}." : string.Empty),
                Recommendation = howTo,
                Evidence = evidence,
            };
        }
        else if (isLong)
        {
            yield return new Finding
            {
                Id = FindingIds.LongUptime,
                Impact = uptime >= VerdictThresholds.VeryLongUptime ? Impact.Medium : Impact.Low,
                Kind = FindingKind.System,
                Title = $"Aucun vrai redémarrage depuis {Format.Duration(uptime)}",
                Explanation = "Avec le temps, les programmes gardent de la mémoire et des tâches restent actives. Un redémarrage remet tout à neuf."
                    + (os.FastStartupEnabled == true ? " Vous éteignez peut-être le PC chaque soir : avec le démarrage rapide, Windows ne repart pas de zéro pour autant." : string.Empty),
                Recommendation = howTo,
                Evidence = evidence,
            };
        }
    }
}

internal sealed class Windows10SupportRule : IVerdictRule
{
    private const int LastBuild = 19045;

    // Seulement les versions grand public connues : une préversion ou une version future ne déclenche rien.
    private static readonly HashSet<int> Builds =
        [10240, 10586, 14393, 15063, 16299, 17134, 17763, 18362, 18363, 19041, 19042, 19043, 19044, LastBuild];

    // Ces éditions ont leur propre calendrier de support, plus long.
    private static readonly string[] OtherLifecycles = ["LTSC", "LTSB", "Server", "IoT"];

    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        var os = snapshot.Os;
        if (os.Build is not { } build || !Builds.Contains(build)
            || os.Name?.Contains("Windows 10", StringComparison.OrdinalIgnoreCase) != true
            || OtherLifecycles.Any(e => os.Name.Contains(e, StringComparison.OrdinalIgnoreCase))
            || snapshot.TakenAt < VerdictThresholds.Windows10EndOfSupport)
        {
            yield break;
        }

        yield return new Finding
        {
            Id = FindingIds.Windows10Support,
            Impact = Impact.Medium,
            Kind = FindingKind.System,
            Title = "Windows 10 n'est plus pris en charge par Microsoft",
            Explanation = "Depuis le 14 octobre 2025, Windows 10 ne reçoit plus de mises à jour de sécurité gratuites par défaut. "
                + "Le PC continue de fonctionner et cela ne le ralentit pas, mais il devient moins protégé avec le temps.",
            Recommendation = "Si votre PC est compatible, le passage à Windows 11 est gratuit : Paramètres, puis Windows Update, vous le dira. "
                + (build == LastBuild
                    ? "Sinon, regardez au même endroit si les mises à jour de sécurité étendues (ESU) vous sont proposées ; si vous y êtes déjà inscrit, vous restez protégé pendant leur durée."
                    : "Installez au moins la dernière version de Windows 10 (22H2) : elle seule peut recevoir les mises à jour de sécurité étendues (ESU)."),
            Evidence = [$"Version : {Format.Text(os.Name)} {os.DisplayVersion}".TrimEnd() + $", build {build.ToString(CultureInfo.InvariantCulture)}"],
        };
    }
}

/// <summary>Le mode économie d'énergie bride un PC fixe sans rien lui apporter.</summary>
internal sealed class PowerPlanRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        if (snapshot.Os is not { IsLaptop: false, PowerPlan: { } plan } || !IsPowerSaver(plan))
        {
            yield break;
        }

        yield return new Finding
        {
            Id = FindingIds.PowerSaver,
            Impact = Impact.Medium,
            Kind = FindingKind.System,
            Title = "Le PC est réglé pour économiser l'énergie",
            Explanation = "Ce réglage limite volontairement la vitesse du processeur. Il est utile sur batterie, pas sur un PC fixe.",
            Recommendation = "Panneau de configuration, Options d'alimentation, puis choisissez « Utilisation normale ».",
            Evidence = [$"Mode d'alimentation actif : {plan.Trim()}"],
        };
    }

    /// <summary>Le nom dépend de la langue et de la version (« Économie d'énergie », « Économies d’énergie », « Power saver »).</summary>
    internal static bool IsPowerSaver(string plan)
    {
        var builder = new StringBuilder(plan.Length);
        foreach (var character in plan.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        var text = builder.ToString();
        return text.Contains("power saver", StringComparison.Ordinal)
            || (text.Contains("economi", StringComparison.Ordinal) && text.Contains("energie", StringComparison.Ordinal));
    }
}
