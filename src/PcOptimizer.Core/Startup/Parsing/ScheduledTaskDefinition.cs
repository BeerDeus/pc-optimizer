using System.Xml;
using System.Xml.Linq;

namespace PcOptimizer.Core.Startup.Parsing;

/// <summary>Ce qui nous intéresse dans la définition XML d'une tâche planifiée.</summary>
public sealed record ScheduledTaskDefinition
{
    /// <summary>Vrai si un déclencheur « à l'ouverture de session » est actif.</summary>
    public bool RunsAtLogon { get; init; }

    /// <summary>Vrai si la tâche s'exécute AUSSI à heure fixe : la désactiver arrêterait ce travail régulier.</summary>
    public bool RunsOnSchedule { get; init; }

    /// <summary>Premier programme lancé ; <c>null</c> si la tâche appelle un composant interne.</summary>
    public string? Program { get; init; }

    public string? Arguments { get; init; }

    /// <summary><c>null</c> si le texte n'est pas une définition de tâche lisible.</summary>
    public static ScheduledTaskDefinition? Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        XElement? root;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), settings);
            root = XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }

        if (root is null || root.Name.LocalName != "Task")
        {
            return null;
        }

        var triggers = Child(root, "Triggers")?.Elements().Where(IsActive).ToList() ?? [];
        var program = Child(root, "Actions")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Exec");
        return new ScheduledTaskDefinition
        {
            RunsAtLogon = triggers.Exists(t => t.Name.LocalName == "LogonTrigger"),
            RunsOnSchedule = triggers.Exists(t =>
                t.Name.LocalName == "CalendarTrigger"
                || (t.Name.LocalName == "TimeTrigger" && Child(t, "Repetition") is not null)),
            Program = Text(program, "Command"),
            Arguments = Text(program, "Arguments"),
        };
    }

    // Sans élément Enabled, un déclencheur est actif.
    private static bool IsActive(XElement trigger) => Text(trigger, "Enabled") is not ("false" or "0");

    // Par nom local : l'espace de noms varie selon l'ancienneté de la tâche.
    private static XElement? Child(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static string? Text(XElement? parent, string name) =>
        Child(parent, name)?.Value.Trim() is { Length: > 0 } text ? text : null;
}
