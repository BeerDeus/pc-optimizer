using System.Globalization;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Noms et chemins utilisés par le déplacement.</summary>
internal static class MoveNames
{
    public const string PayloadName = "contenu";

    private const int MaxNameLength = 255;

    public static string ShortId(Guid job) => job.ToString("N")[..12];

    public static string MarkerName(Guid job) => ".pcopt-" + ShortId(job);

    public static string Partial(string destination, Guid job) =>
        Join(Parent(destination), WithSuffix(Leaf(destination), $".pcopt-{ShortId(job)}.partiel"));

    public static string OriginalAside(string source, Guid job) =>
        Join(Parent(source), WithSuffix(Leaf(source), $".pcopt-original-{ShortId(job)}"));

    public static string Join(string directory, string relative) =>
        directory.EndsWith('\\') ? directory + relative : directory + '\\' + relative;

    /// <summary>
    /// Le chemin doit être normalisé et ne pas être une racine. C'est lui qu'il faut interroger pour connaître le volume :
    /// après la bascule, l'élément lui-même peut être un lien vers l'autre disque.
    /// </summary>
    public static string Parent(string path)
    {
        var separator = path.LastIndexOf('\\');
        return separator == 2 ? path[..3] : path[..separator];
    }

    public static string Leaf(string path) => path[(path.LastIndexOf('\\') + 1)..];

    /// <summary>Premier nom libre : « nom », « nom (2) », « nom (3) »…</summary>
    public static string FirstFree(IMoveFileSystem files, string path, bool isDirectory)
    {
        var candidate = path;
        for (var number = 2; files.Find(candidate) is not null; number++)
        {
            candidate = Join(Parent(path), Numbered(Leaf(path), number, isDirectory));
        }

        return candidate;
    }

    public static string Numbered(string name, int number, bool isDirectory)
    {
        var dot = isDirectory ? -1 : name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, string.Empty);
        return WithSuffix(stem, string.Create(CultureInfo.InvariantCulture, $" ({number}){extension}"));
    }

    /// <summary>« rapport.txt » → « rapport (copie précédente).txt ».</summary>
    public static string PreviousCopy(string name)
    {
        var dot = name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, string.Empty);
        return WithSuffix(stem, " (copie précédente)" + extension);
    }

    /// <summary>
    /// Faux pour un nom que Windows réinterpréterait (« NUL », point final…) ou qui n'est pas du texte valide :
    /// il ne pourrait pas être écrit fidèlement dans le journal.
    /// </summary>
    public static bool IsSupported(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (!char.IsSurrogate(name[i]))
            {
                continue;
            }

            if (i + 1 >= name.Length || !char.IsSurrogatePair(name[i], name[i + 1]))
            {
                return false;
            }

            i++;
        }

        // TryNormalize accepterait « a/b » comme deux segments.
        return name.Length > 0 && !name.AsSpan().ContainsAny('\\', '/')
            && WindowsPath.TryNormalize(@"C:\" + name, out var normalized) && normalized.Length == name.Length + 3;
    }

    private static string WithSuffix(string name, string suffix)
    {
        if (suffix.Length >= MaxNameLength)
        {
            // Extension démesurée : le nom complet reste unique grâce au numéro placé en tête du suffixe.
            suffix = suffix[..(MaxNameLength / 2)];
        }

        var length = Math.Min(name.Length, MaxNameLength - suffix.Length);
        if (length > 0 && length < name.Length && char.IsHighSurrogate(name[length - 1]))
        {
            length--;
        }

        return name[..length] + suffix;
    }
}
