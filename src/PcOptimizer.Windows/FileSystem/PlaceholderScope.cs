using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.FileSystem;

/// <summary>
/// Demande à Windows de ne pas déguiser les fichiers OneDrive en fichiers ordinaires, sur le thread courant
/// seulement : le reste du processus (Explorateur intégré, WPF) garde son comportement.
/// </summary>
internal readonly ref struct PlaceholderScope
{
    private static volatile bool _isUnsupported;

    private readonly sbyte _previous;

    private PlaceholderScope(sbyte previous) => _previous = previous;

    public static PlaceholderScope Expose()
    {
        if (_isUnsupported)
        {
            return new(-1);
        }

        try
        {
            return new(ScanningNative.RtlSetThreadPlaceholderCompatibilityMode(ScanningNative.ExposePlaceholders));
        }
        catch (EntryPointNotFoundException)
        {
            // Windows 10 trop ancien : il ne déguise pas non plus les fichiers, il n'y a rien à changer.
            _isUnsupported = true;
            return new(-1);
        }
    }

    public void Dispose()
    {
        if (_previous >= 0)
        {
            _ = ScanningNative.RtlSetThreadPlaceholderCompatibilityMode(_previous);
        }
    }
}
