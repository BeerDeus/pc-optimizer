using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PcOptimizer.App.Controls;

/// <summary>Visible si la valeur est vraie, non nulle, non vide. <see cref="Negate"/> inverse la règle.</summary>
[ValueConversion(typeof(object), typeof(Visibility))]
public sealed class VisibleWhen : IValueConverter
{
    public bool Negate { get; init; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            ICollection c => c.Count > 0,
            _ => true,
        };
        return hasValue != Negate ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Vrai devient faux, et inversement.</summary>
[ValueConversion(typeof(bool), typeof(bool))]
public sealed class Not : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>Position affichée à partir de 1.</summary>
[ValueConversion(typeof(int), typeof(string))]
public sealed class OneBased : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index ? (index + 1).ToString(CultureInfo.InvariantCulture) + "." : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
