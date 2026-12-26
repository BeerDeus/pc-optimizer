using System.Windows;

namespace PcOptimizer.App;

/// <summary>Dernier recours quand la fenêtre principale ne peut pas s'afficher : jamais de fermeture silencieuse.</summary>
public partial class FatalErrorWindow : Window
{
    public FatalErrorWindow(string message, string? detail, string? logDirectory)
    {
        InitializeComponent();
        MessageText.Text = message;
        DetailText.Text = detail ?? string.Empty;
        Details.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        LogText.Text = logDirectory ?? string.Empty;
        LogPanel.Visibility = logDirectory is null ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.Click += (_, _) => Close();
        Loaded += (_, _) => CloseButton.Focus();
    }
}
