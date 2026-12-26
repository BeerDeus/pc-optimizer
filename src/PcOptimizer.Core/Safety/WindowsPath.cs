using System.Diagnostics.CodeAnalysis;

namespace PcOptimizer.Core.Safety;

/// <summary>
/// Analyse stricte des chemins Windows, sans accès disque et indépendante du système hôte.
/// Tout ce qui est ambigu (« .. », flux alternatifs, UNC, périphériques, points ou espaces finaux) est refusé
/// au lieu d'être interprété.
/// </summary>
public static class WindowsPath
{
    public const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    private const int MaxLength = 32_000;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Forme canonique « X:\a\b » sans barre finale (sauf racine), ou <c>false</c> si le chemin est refusé.</summary>
    public static bool TryNormalize([NotNullWhen(true)] string? path, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxLength)
        {
            return false;
        }

        var text = path.Replace('/', '\\');
        if (text.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\')
        {
            return false;
        }

        var segments = text[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (!IsValidSegment(segment))
            {
                return false;
            }
        }

        normalized = $"{char.ToUpperInvariant(text[0])}:\\{string.Join('\\', segments)}";
        return true;
    }

    /// <summary>Segments après la racine. Le chemin doit être normalisé.</summary>
    public static string[] Segments(string normalized) =>
        normalized[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);

    public static bool IsRoot(string normalized) => normalized.Length == 3;

    public static bool AreEqual(string left, string right) => string.Equals(left, right, Comparison);

    /// <summary>Vrai si <paramref name="path"/> est strictement à l'intérieur de <paramref name="directory"/>.</summary>
    public static bool IsStrictlyUnder(string path, string directory)
    {
        var prefix = directory.EndsWith('\\') ? directory : directory + '\\';
        return path.Length > prefix.Length && path.StartsWith(prefix, Comparison);
    }

    public static bool IsSameOrUnder(string path, string directory) =>
        AreEqual(path, directory) || IsStrictlyUnder(path, directory);

    private static bool IsValidSegment(string segment)
    {
        // Couvre aussi « . » et « .. ». Win32 supprime en silence les points et espaces finaux :
        // le nom contrôlé ne serait alors plus le nom utilisé.
        if (segment.Length > 255 || segment[^1] is '.' or ' ')
        {
            return false;
        }

        foreach (var c in segment)
        {
            if (c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                return false;
            }
        }

        var dot = segment.IndexOf('.', StringComparison.Ordinal);
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
        return !DeviceNames.Contains(stem);
    }
}
