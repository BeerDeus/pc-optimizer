using System.Windows;

namespace PcOptimizer.App.Controls;

/// <summary>Durées des seules animations de l'application, coupées si Windows ou les Paramètres le demandent.</summary>
public static class Motion
{
    public static bool IsReduced { get; set; }

    public static Duration ScreenChange { get; } = new(TimeSpan.FromMilliseconds(120));

    public static Duration GaugeFill { get; } = new(TimeSpan.FromMilliseconds(300));

    public static Duration Hover { get; } = new(TimeSpan.FromMilliseconds(80));
}
