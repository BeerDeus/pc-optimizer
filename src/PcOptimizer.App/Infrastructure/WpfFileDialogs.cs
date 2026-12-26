using System.Windows;
using Microsoft.Win32;
using PcOptimizer.App.Services;

namespace PcOptimizer.App.Infrastructure;

public sealed class WpfFileDialogs : IFileDialogs
{
    public string? PickSavePath(string title, string suggestedName, string filter)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = suggestedName,
            Filter = filter,
            AddExtension = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),

            // Aucun fichier n'est jamais remplacé (voir ReportWriter) : la question « Remplacer ? » serait trompeuse.
            OverwritePrompt = false,
        };
        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }
}
