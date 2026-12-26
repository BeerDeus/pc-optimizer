using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App.Services;

/// <summary>Demande un emplacement, écrit le rapport sans jamais remplacer un fichier, puis propose de le montrer.</summary>
public sealed class ReportSaver(IFileDialogs dialogs, IShellOpener opener, ILocalLog log)
{
    public const string HtmlFilter = "Page web (*.html)|*.html";
    public const string JsonFilter = "Données JSON (*.json)|*.json";

    /// <param name="show">Affiche un message sur l'écran appelant ; <c>null</c> le retire.</param>
    public async Task SaveAsync(string suggestedName, string filter, Func<string> render, Action<NoticeViewModel?> show)
    {
        ArgumentNullException.ThrowIfNull(show);
        if (dialogs.PickSavePath("Enregistrer le rapport", suggestedName, filter) is not { } path)
        {
            return;
        }

        show(null);
        try
        {
            var content = await Task.Run(render);
            var written = await ReportWriter.WriteAsync(path, content, CancellationToken.None);
            show(new NoticeViewModel(
                NoticeKind.Success, $"Rapport enregistré : {written}", "Ouvrir l'emplacement", () => _ = ShowAsync(written, show), () => show(null)));
        }
        catch (Exception e)
        {
            log.Error("Export du rapport", e);
            show(new NoticeViewModel(
                NoticeKind.Warning,
                "Le rapport n'a pas pu être enregistré à cet emplacement. Choisissez un autre dossier, par exemple Documents.",
                dismiss: () => show(null)));
        }
    }

    private async Task ShowAsync(string path, Action<NoticeViewModel?> show)
    {
        var shown = false;
        try
        {
            shown = await opener.ShowInExplorer(path);
        }
        catch (Exception e)
        {
            log.Error("Ouverture de l'emplacement", e);
        }

        if (!shown)
        {
            show(new NoticeViewModel(
                NoticeKind.Warning, $"L'Explorateur n'a pas pu s'ouvrir. Votre rapport est bien enregistré : {path}", dismiss: () => show(null)));
        }
    }
}
