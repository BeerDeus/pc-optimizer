using PcOptimizer.Core.Scanning;

namespace PcOptimizer.App.ViewModels;

/// <summary>Usage d'un dossier du premier niveau, et sa teinte : la même dans la jauge et dans la carte.</summary>
public sealed record DiskUsage(string Label, GaugeTone Tone)
{
    public static DiskUsage Users { get; } = new("Vos fichiers et sessions", GaugeTone.Tree1);

    public static DiskUsage Programs { get; } = new("Programmes", GaugeTone.Tree2);

    public static DiskUsage Windows { get; } = new("Windows", GaugeTone.Tree3);

    public static DiskUsage Others { get; } = new("Autres", GaugeTone.Tree5);

    public static DiskUsage Unread { get; } = new("Non détaillé", GaugeTone.Tree6);

    /// <summary>Usage du dossier, hérité du dossier du premier niveau qui le contient.</summary>
    public static DiskUsage Of(FolderNode folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var node = folder;
        while (node.Parent is { Parent: not null } parent)
        {
            node = parent;
        }

        return node.Name.ToUpperInvariant() switch
        {
            "USERS" => Users,
            "PROGRAM FILES" or "PROGRAM FILES (X86)" or "PROGRAMDATA" => Programs,
            "WINDOWS" or "WINDOWS.OLD" or "$WINDOWS.~BT" or "RECOVERY" => Windows,
            _ => Others,
        };
    }
}
