using PcOptimizer.Core.Scanning;

namespace PcOptimizer.App.ViewModels;

/// <summary>
/// Noms montrés par l'Explorateur français : « Users » s'y appelle « Utilisateurs », « Pictures » s'appelle « Images ».
/// Seulement pour les dossiers standard, à leur place standard.
/// </summary>
public static class FolderNames
{
    private static readonly Dictionary<string, string> AtRoot = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Users"] = "Utilisateurs",
        ["Program Files"] = "Programmes",
        ["Program Files (x86)"] = "Programmes (x86)",
        ["$Recycle.Bin"] = "Corbeille",
    };

    private static readonly Dictionary<string, string> InProfile = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Desktop"] = "Bureau",
        ["Downloads"] = "Téléchargements",
        ["Pictures"] = "Images",
        ["Videos"] = "Vidéos",
        ["Music"] = "Musique",
    };

    public static string Display(FolderNode folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.Parent is not { } parent)
        {
            return $"Disque {folder.Name.TrimEnd('\\')}";
        }

        if (parent.Parent is null)
        {
            return AtRoot.GetValueOrDefault(folder.Name, folder.Name);
        }

        // C:\Users\<session>\<dossier>
        var isInProfile = parent.Parent is { Parent: { Parent: null }, Name: var users } && users.Equals("Users", StringComparison.OrdinalIgnoreCase);
        return isInProfile ? InProfile.GetValueOrDefault(folder.Name, folder.Name) : folder.Name;
    }
}
