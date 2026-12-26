using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Cleaning;

/// <summary>Navigateurs dont le dossier existe, avec leurs seules cibles autorisées.</summary>
public sealed class BrowserCaches(ICleanupFileSystem files, ISystemLocationsProvider locations, IRunningPrograms programs)
{
    public sealed record InstalledBrowser(BrowserDefinition Definition, IReadOnlyList<CleanupTarget> Targets);

    public IReadOnlyList<InstalledBrowser> Find() =>
    [
        .. CleanupTargets.BrowserTargets(locations.Get().LocalAppData)
            .GroupBy(t => t.Browser, t => t.Target)
            .Where(g => Exists(g.First().BaseDirectory))
            .Select(g => new InstalledBrowser(g.Key, [.. g])),
    ];

    public bool IsOpen(InstalledBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        return programs.IsRunning(browser.Definition.ProcessName);
    }

    private bool Exists(string directory)
    {
        try
        {
            return files.Find(directory) is { IsDirectory: true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Le moteur rencontrera la même erreur et la signalera.
            return true;
        }
    }
}
