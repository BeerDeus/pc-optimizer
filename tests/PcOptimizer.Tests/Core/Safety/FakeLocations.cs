using PcOptimizer.Core.Safety;

namespace PcOptimizer.Tests.Core.Safety;

/// <summary>PC fictif : aucun de ces chemins n'est lu ni modifié.</summary>
internal sealed class FakeLocations : ISystemLocationsProvider
{
    public static SystemLocations Default { get; } = new()
    {
        SystemDrive = @"C:\",
        WindowsDirectory = @"C:\Windows",
        ProgramFilesDirectories = [@"C:\Program Files", @"C:\Program Files (x86)"],
        ProgramData = @"C:\ProgramData",
        UsersDirectory = @"C:\Users",
        UserProfile = @"C:\Users\Zoé",
        LocalAppData = @"C:\Users\Zoé\AppData\Local",
        RoamingAppData = @"C:\Users\Zoé\AppData\Roaming",
        AppDataDirectory = @"C:\Users\Zoé\AppData\Local\PCOptimizer",
        ExecutablePath = @"C:\Outils\PCOptimizer.exe",
    };

    public SystemLocations Locations { get; init; } = Default;

    public SystemLocations Get() => Locations;
}

internal sealed class FakeResolver : IPathResolver
{
    /// <summary>Lien → cible, appliqué au préfixe le plus long.</summary>
    public Dictionary<string, string?> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Resolve(string path)
    {
        var link = Links.Keys
            .Where(k => path.Equals(k, StringComparison.OrdinalIgnoreCase) || path.StartsWith(k + '\\', StringComparison.OrdinalIgnoreCase))
            .MaxBy(k => k.Length);
        if (link is null)
        {
            return path;
        }

        return Links[link] is { } target ? target + path[link.Length..] : null;
    }
}
