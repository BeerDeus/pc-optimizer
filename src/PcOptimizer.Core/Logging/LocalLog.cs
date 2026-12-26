using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PcOptimizer.Core.Logging;

/// <summary>Journal technique, écrit seulement sur ce PC.</summary>
public interface ILocalLog
{
    string DirectoryPath { get; }

    /// <summary>N'échoue jamais : un journal illisible ne doit pas masquer l'erreur d'origine.</summary>
    void Error(string context, Exception exception);
}

/// <summary>
/// Un fichier texte par mois, plafonné en taille. Les messages d'erreur de Windows citent souvent un fichier
/// (« impôts 2025.pdf ») : tout emplacement est retiré avant l'écriture.
/// </summary>
public sealed partial class LocalLog(string directory, TimeProvider? time = null, long maxFileBytes = 2 * 1024 * 1024) : ILocalLog
{
    private const int MaxInnerExceptions = 5;

    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string DirectoryPath { get; } = directory;

    public void Error(string context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);
        var now = _time.GetUtcNow();
        var entry = Describe(now, context, exception);
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var file = new FileInfo(Path.Join(DirectoryPath, $"journal-{now.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.txt"));
                if (!file.Exists || file.Length < maxFileBytes)
                {
                    File.AppendAllText(file.FullName, entry);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // Disque plein ou dossier inaccessible : l'interface affiche déjà l'erreur d'origine.
            }
        }
    }

    internal static string RemoveLocations(string text) => LocationPattern().Replace(text, "[emplacement]");

    private static string Describe(DateTimeOffset date, string context, Exception exception)
    {
        var text = new StringBuilder()
            .Append(date.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture))
            .Append("  ")
            .AppendLine(RemoveLocations(context));
        var depth = 0;
        for (var current = exception; current is not null && depth < MaxInnerExceptions; current = current.InnerException, depth++)
        {
            text.Append("  ").Append(current.GetType().FullName).Append(" : ").AppendLine(RemoveLocations(current.Message));
            if (current.StackTrace is { } trace)
            {
                text.AppendLine(trace);
            }
        }

        return text.AppendLine().ToString();
    }

    // Lettre de lecteur, chemin réseau ou chemin étendu, jusqu'à la fin de la ligne : un nom de fichier peut contenir
    // une apostrophe ou un guillemet.
    [GeneratedRegex("""(?:\b[A-Za-z]:[\\/]|\\\\)[^\r\n]*""")]
    private static partial Regex LocationPattern();
}
