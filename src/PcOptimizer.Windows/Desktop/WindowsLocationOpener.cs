using System.Diagnostics;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Windows.Desktop;

public sealed class WindowsLocationOpener(ISystemLocationsProvider locations) : ILocationOpener
{
    public void OpenFolder(string directory) => Start(Quote(directory));

    public void ShowInFolder(string path) => Start("/select," + Quote(path));

    internal static string Quote(string path)
    {
        // Un chemin Windows ne contient jamais de guillemet : en trouver un signale une donnée douteuse.
        if (!Path.IsPathFullyQualified(path) || path.Contains('"'))
        {
            throw new ArgumentException("Emplacement invalide.", nameof(path));
        }

        // « "C:\" » serait lu comme un guillemet échappé.
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        return trimmed.EndsWith('\\') ? trimmed : $"\"{trimmed}\"";
    }

    private void Start(string arguments)
    {
        // Chemin complet : jamais un « explorer.exe » trouvé ailleurs.
        var explorer = Path.Join(locations.Get().WindowsDirectory, "explorer.exe");
        using var process = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
    }
}
