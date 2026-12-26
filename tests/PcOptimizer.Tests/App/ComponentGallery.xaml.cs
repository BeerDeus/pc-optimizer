using System.Collections;
using System.Windows;
using PcOptimizer.App.Controls;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.Tests.App;

public partial class ComponentGallery : Window
{
    private const long Go = 1024L * 1024 * 1024;

    public ComponentGallery()
    {
        InitializeComponent();
        GaugeRecoverable.Model = new GaugeModel
        {
            Title = "Disque C:",
            Subtitle = "Windows",
            TotalBytes = 476 * Go,
            FreeBytes = 38 * Go,
            Segments = [new("Occupé", 410 * Go), new("Récupérable", 28 * Go, GaugeTone.Marked)],
        };
        GaugeAfter.Model = new GaugeModel
        {
            Title = "Disque D:",
            Subtitle = "Données",
            TotalBytes = 931 * Go,
            FreeBytes = 620 * Go,
            Segments = [new("Occupé", 311 * Go)],
            FreeAfterBytes = 534 * Go,
            SegmentsAfter = [new("Occupé", 311 * Go), new("Fichiers déplacés", 86 * Go, GaugeTone.Marked)],
        };
        GaugeUsage.Model = new GaugeModel
        {
            Title = "Disque C:",
            Subtitle = "par usage",
            TotalBytes = 476 * Go,
            FreeBytes = 150 * Go,
            Segments =
            [
                new("Vos fichiers", 140 * Go, GaugeTone.Tree1),
                new("Programmes", 82 * Go, GaugeTone.Tree2),
                new("Jeux", 60 * Go, GaugeTone.Tree3),
                new("Windows", 34 * Go, GaugeTone.Tree4),
                new("Autres", 10 * Go, GaugeTone.Tree5),
            ],
        };
        GaugeUnknown.Model = new GaugeModel { Title = "Disque E:", Subtitle = "Amovible" };
        var icons = new ResourceDictionary { Source = new Uri("/PCOptimizer;component/Themes/Icons.xaml", UriKind.Relative) };
        foreach (var key in icons.Keys.Cast<string>().Order(StringComparer.Ordinal))
        {
            var icon = new PcOptimizer.App.Controls.Icon { Kind = key["Icon.".Length..], Size = 28, Margin = new Thickness(0, 0, 16, 12) };
            icon.SetResourceReference(PcOptimizer.App.Controls.Icon.ForegroundProperty, "Brush.Text");
            Icons.Children.Add(icon);
        }
    }
}
