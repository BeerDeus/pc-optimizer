using System.Globalization;

namespace PcOptimizer.Core.Common;

/// <summary>Mise en forme française des valeurs. Une donnée absente s'affiche toujours « inconnu ».</summary>
public static class Format
{
    public const string Unknown = "inconnu";

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly string[] Units = ["o", "Ko", "Mo", "Go", "To", "Po"];

    public static string Size(long? bytes)
    {
        if (bytes is not { } value)
        {
            return Unknown;
        }

        var magnitude = Math.Abs((double)value);
        var unit = 0;
        while (magnitude >= 1024 && unit < Units.Length - 1)
        {
            magnitude /= 1024;
            unit++;
        }

        var pattern = unit == 0 || magnitude >= 100 ? "0" : "0.#";
        var sign = value < 0 ? "-" : string.Empty;
        return $"{sign}{magnitude.ToString(pattern, French)}\u00A0{Units[unit]}";
    }

    public static string Percent(double? ratio) =>
        ratio is { } value && double.IsFinite(value)
            ? $"{(value * 100).ToString("0", French)}\u00A0%"
            : Unknown;

    public static string Count(long value) => value.ToString("N0", French);

    public static string Temperature(int? celsius) =>
        celsius is { } value ? $"{value.ToString(French)}\u00A0°C" : Unknown;

    public static string Date(DateTimeOffset? date) =>
        date is { } value ? value.ToLocalTime().ToString("d MMMM yyyy", French) : Unknown;

    public static string DateTime(DateTimeOffset? date) =>
        date is { } value ? value.ToLocalTime().ToString("d MMMM yyyy 'à' HH:mm", French) : Unknown;

    public static string Duration(TimeSpan? duration)
    {
        if (duration is not { } value)
        {
            return Unknown;
        }

        if (value.TotalDays >= 1)
        {
            var days = (int)value.TotalDays;
            var suffix = value.Hours > 0 ? $" {value.Hours}\u00A0h" : string.Empty;
            return $"{days}\u00A0jour{(days > 1 ? "s" : string.Empty)}{suffix}";
        }

        if (value.TotalHours >= 1)
        {
            return $"{(int)value.TotalHours}\u00A0h {value.Minutes:00}\u00A0min";
        }

        return value.TotalMinutes >= 1
            ? $"{(int)value.TotalMinutes}\u00A0min"
            : $"{Math.Max(0, (int)value.TotalSeconds)}\u00A0s";
    }

    public static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? Unknown : value.Trim();
}
