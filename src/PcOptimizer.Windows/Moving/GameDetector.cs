using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Windows.Moving;

/// <summary>Jeux Steam et Epic installés, lus dans les fichiers de leurs launchers. Jamais modifiés ni déplacés.</summary>
public sealed class GameDetector : IGameDetector
{
    private readonly ISystemLocationsProvider _locations;
    private readonly Func<IEnumerable<string>> _steamFolders;

    public GameDetector(ISystemLocationsProvider locations)
        : this(locations, ReadSteamFolders)
    {
    }

    internal GameDetector(ISystemLocationsProvider locations, Func<IEnumerable<string>> steamFolders)
    {
        ArgumentNullException.ThrowIfNull(locations);
        _locations = locations;
        _steamFolders = steamFolders;
    }

    public Task<IReadOnlyList<InstalledGame>> DetectAsync(CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<InstalledGame>>(
            () =>
            {
                var locations = _locations.Get();
                var games = new List<InstalledGame>();
                foreach (var library in SteamLibraries())
                {
                    games.AddRange(ReadAll(Path.Combine(library, "steamapps"), "appmanifest_*.acf", cancellationToken)
                        .Select(text => GameManifests.ParseSteamApp(text, library, locations.SystemDrive))
                        .OfType<InstalledGame>());
                }

                games.AddRange(ReadAll(
                        Path.Combine(locations.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests"), "*.item", cancellationToken)
                    .Select(text => GameManifests.ParseEpicItem(text, locations.SystemDrive))
                    .OfType<InstalledGame>());
                return
                [
                    .. games.DistinctBy(g => g.InstallPath, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
                ];
            },
            cancellationToken);

    private IEnumerable<string> SteamLibraries()
    {
        var libraries = new List<string>();
        foreach (var folder in _steamFolders())
        {
            if (!WindowsPath.TryNormalize(folder, out var steam))
            {
                continue;
            }

            libraries.Add(steam);
            if (Read(Path.Combine(steam, "steamapps", "libraryfolders.vdf")) is { } text)
            {
                libraries.AddRange(GameManifests.ParseSteamLibraries(text));
            }
        }

        return libraries.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> ReadAll(string folder, string pattern, CancellationToken cancellationToken)
    {
        string[] files;
        try
        {
            files = Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Bibliothèque sur un disque débranché ou protégé : ses jeux ne sont pas listés.
            yield break;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Read(file) is { } text)
            {
                yield return text;
            }
        }
    }

    /// <summary>Un vrai manifeste fait quelques Ko : au-delà, le fichier est ignoré.</summary>
    private const long MaxManifestBytes = 4 * 1024 * 1024;

    private static string? Read(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxManifestBytes)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Fichier absent ou en cours d'écriture par le launcher.
            return null;
        }
    }

    private static List<string> ReadSteamFolders()
    {
        var folders = new List<string>();
        Add(RegistryHive.CurrentUser, RegistryView.Default, "SteamPath");
        Add(RegistryHive.LocalMachine, RegistryView.Registry32, "InstallPath");
        return folders;

        void Add(RegistryHive hive, RegistryView view, string name)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var steam = root.OpenSubKey(@"SOFTWARE\Valve\Steam");
                if (steam?.GetValue(name) is string { Length: > 0 } folder)
                {
                    folders.Add(folder);
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
            {
                // Steam est alors considéré comme absent.
            }
        }
    }
}
