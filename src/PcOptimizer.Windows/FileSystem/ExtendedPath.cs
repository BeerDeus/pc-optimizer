namespace PcOptimizer.Windows.FileSystem;

/// <summary>Préfixe « \\?\ » : chemins longs acceptés et aucune réinterprétation du nom par Win32.</summary>
public static class ExtendedPath
{
    private const string Prefix = @"\\?\";

    public static string Add(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? path : Prefix + path.Replace('/', '\\');
    }

    /// <summary>Retire le préfixe d'un chemin local ; laisse les autres formes intactes.</summary>
    public static string Remove(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.StartsWith(Prefix, StringComparison.Ordinal) && path.Length > 5 && path[5] == ':' ? path[4..] : path;
    }
}
