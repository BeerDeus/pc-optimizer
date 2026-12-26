using System.Globalization;
using System.Text.Json;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Lecture des fichiers de Steam et d'Epic, sans accès disque. Un fichier incompréhensible est ignoré.</summary>
public static class GameManifests
{
    /// <summary>Bibliothèques déclarées dans steamapps\libraryfolders.vdf, ancien et nouveau format.</summary>
    public static IReadOnlyList<string> ParseSteamLibraries(string vdf)
    {
        if (VdfParser.Parse(vdf)?["libraryfolders"] is not { } folders)
        {
            return [];
        }

        return
        [
            .. folders.Children
                .Where(c => int.TryParse(c.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .Select(c => c.Value.Value ?? c.Value["path"]?.Value)
                .Select(p => WindowsPath.TryNormalize(p, out var path) ? path : null)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <param name="acf">Contenu d'un appmanifest_*.acf.</param>
    /// <param name="library">Bibliothèque qui le contient.</param>
    /// <param name="systemDrive">« C:\ ».</param>
    public static InstalledGame? ParseSteamApp(string acf, string library, string systemDrive)
    {
        if (VdfParser.Parse(acf)?["AppState"] is not { } app
            || app["installdir"]?.Value is not { Length: > 0 } folder
            || !WindowsPath.TryNormalize($@"{library}\steamapps\common\{folder}", out var path))
        {
            return null;
        }

        var name = app["name"]?.Value is { Length: > 0 } declared ? declared : folder;
        var size = long.TryParse(app["SizeOnDisk"]?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes > 0
            ? bytes
            : (long?)null;
        return new(GameLauncher.Steam, name, path, size, IsOn(systemDrive, path));
    }

    /// <param name="json">Contenu d'un manifeste .item.</param>
    /// <param name="systemDrive">« C:\ ».</param>
    public static InstalledGame? ParseEpicItem(string json, string systemDrive)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "InstallLocation") is not { } location
                || !WindowsPath.TryNormalize(location, out var path))
            {
                return null;
            }

            var size = root.TryGetProperty("InstallSize", out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out var bytes) && bytes > 0
                ? bytes
                : (long?)null;
            return new(GameLauncher.Epic, Text(root, "DisplayName") ?? MoveNames.Leaf(path), path, size, IsOn(systemDrive, path));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Manifeste en cours d'écriture ou abîmé : ce jeu n'est pas listé.
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static bool IsOn(string drive, string path) => path.StartsWith(drive, WindowsPath.Comparison);
}
