namespace PcOptimizer.Core.Common;

public interface IShellOpener
{
    /// <summary>
    /// Ouvre l'Explorateur sur le dossier qui contient l'élément et le sélectionne, sans l'ouvrir lui-même.
    /// Renvoie <c>false</c> si l'élément n'existe plus ou si l'Explorateur a refusé.
    /// </summary>
    Task<bool> ShowInExplorer(string path);
}
