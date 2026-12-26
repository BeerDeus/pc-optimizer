namespace PcOptimizer.App.Services;

public interface IFileDialogs
{
    /// <summary>Emplacement choisi pour enregistrer un rapport, ou <c>null</c> si l'utilisateur renonce.</summary>
    string? PickSavePath(string title, string suggestedName, string filter);

    string? PickFolder(string title, string? initialDirectory);

    string? PickFile(string title);
}
