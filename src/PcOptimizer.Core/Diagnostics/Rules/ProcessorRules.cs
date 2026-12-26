using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Diagnostics.Rules;

/// <summary>On ne juge pas un processeur sur son nom : seul un nombre de cœurs très faible est démontrable.</summary>
internal sealed class WeakProcessorRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        var cpu = snapshot.Cpu;
        if (cpu.LogicalCores is not (>= 1 and <= VerdictThresholds.WeakCpuLogicalCores and var cores))
        {
            yield break;
        }

        var evidence = new List<string>
        {
            $"Processeur : {Format.Text(cpu.Name)}",
            $"Cœurs utilisables par Windows : {cores}",
        };
        if (cpu.Load is { } load)
        {
            evidence.Add($"Charge pendant la mesure : {Format.Percent(load)}");
        }

        yield return new Finding
        {
            Id = FindingIds.CpuWeak,
            Impact = cpu.Load >= VerdictThresholds.WeakCpuBusyLoad ? Impact.High : Impact.Medium,
            Kind = FindingKind.Hardware,
            Title = "Le processeur est limité pour Windows aujourd'hui",
            Explanation = (cores == 1
                    ? "Il ne peut traiter qu'une seule tâche à la fois. "
                    : "Il ne peut traiter que deux tâches à la fois. ")
                + "C'est peu quand Windows, l'antivirus et le navigateur travaillent en même temps. Aucun réglage ne le rendra plus puissant.",
            Recommendation = "Gardez peu de programmes ouverts et limitez ceux qui se lancent au démarrage. Le processeur se remplace rarement : au besoin, c'est le PC qu'il faudra changer.",
            Evidence = evidence,
            Screen = SuggestedScreen.Startup,
        };
    }
}

/// <summary>Programme qui occupe le processeur pendant la mesure. Elle ne dure qu'environ 2 secondes : on reste prudent.</summary>
internal sealed class BusyProcessorRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        var top = snapshot.Processes
            .Where(p => p.CpuLoad is >= VerdictThresholds.BusyProgramLow and <= 1.01 && !KnownProcesses.IsIgnored(p))
            .MaxBy(p => p.CpuLoad);
        if (top is null)
        {
            yield break;
        }

        var name = KnownProcesses.DisplayName(top);
        var background = KnownProcesses.BackgroundWork(top);
        var closable = KnownProcesses.IsClosable(top);
        yield return new Finding
        {
            Id = FindingIds.CpuBusy,

            // Une tâche de Windows se termine seule : jamais plus qu'une remarque.
            Impact = closable && top.CpuLoad >= VerdictThresholds.BusyProgramMedium ? Impact.Medium : Impact.Low,
            Kind = closable ? FindingKind.Software : FindingKind.System,
            Title = closable
                ? $"{name} sollicitait beaucoup le processeur pendant l'analyse"
                : "Windows travaillait en arrière-plan pendant l'analyse",
            Explanation = closable
                ? $"Ce programme utilisait {Format.Percent(top.CpuLoad)} du processeur. La mesure n'a duré que quelques secondes : c'est peut-être passager."
                : $"{Capitalize(background ?? $"une tâche de Windows ({name}) était active")}. Cela utilisait {Format.Percent(top.CpuLoad)} du processeur. C'est normal et temporaire.",
            Recommendation = closable
                ? $"Relancez l'analyse dans quelques minutes. Si {name} est toujours là alors que vous ne l'utilisez pas, enregistrez votre travail et fermez-le."
                : "Laissez le PC allumé et branché le temps qu'il termine, puis relancez l'analyse.",
            Evidence = [$"{name} : {Format.Percent(top.CpuLoad)} du processeur pendant une mesure d'environ 2 secondes"],
        };
    }

    private static string Capitalize(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}

internal sealed class ProcessorTemperatureRule : IVerdictRule
{
    public IEnumerable<Finding> Evaluate(DiagnosticSnapshot snapshot)
    {
        if (Facts.Temperature(snapshot.Cpu.TemperatureCelsius) is not (>= VerdictThresholds.CpuHot and var temperature))
        {
            yield break;
        }

        yield return new Finding
        {
            Id = FindingIds.CpuHot,
            Impact = temperature >= VerdictThresholds.CpuVeryHot ? Impact.High : Impact.Medium,
            Kind = FindingKind.Hardware,
            Title = $"Le processeur est trop chaud ({Format.Temperature(temperature)})",
            Explanation = "Un processeur trop chaud ralentit volontairement pour se protéger. La poussière et une ventilation gênée en sont les causes habituelles.",
            Recommendation = "Dégagez et dépoussiérez les aérations, et posez un portable sur une surface dure. Si cela continue, faites vérifier la ventilation.",
            Evidence =
            [
                $"Température mesurée : {Format.Temperature(temperature)}",
                $"Seuil d'alerte : {Format.Temperature(VerdictThresholds.CpuHot)}",
            ],
        };
    }
}
