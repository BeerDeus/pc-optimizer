using Microsoft.Win32;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Windows.Startup;

/// <summary>Racine de registre. Les tests la placent dans une clé jetable, jamais dans les vraies clés de démarrage.</summary>
internal sealed record RegistryRoot(RegistryHive Hive, string Prefix = "")
{
    public RegistryKey? OpenRead(string path)
    {
        using var root = OpenBase();
        return root.OpenSubKey(Prefix + path, writable: false);
    }

    public RegistryKey? OpenWrite(string path)
    {
        using var root = OpenBase();
        return root.OpenSubKey(Prefix + path, writable: true);
    }

    public RegistryKey OpenOrCreate(string path)
    {
        using var root = OpenBase();
        return root.CreateSubKey(Prefix + path, writable: true);
    }

    // Vue 64 bits explicite : la partie 32 bits est lue par son vrai chemin WOW6432Node.
    private RegistryKey OpenBase() => RegistryKey.OpenBaseKey(Hive, RegistryView.Registry64);
}

/// <summary>Emplacements de démarrage de Windows, identiques à ceux du Gestionnaire des tâches.</summary>
internal sealed record StartupLocations
{
    public const string PackagedApps = AppModel + @"\SystemAppData";
    public const string InstalledPackages = AppModel + @"\Repository\Packages";

    private const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion";
    private const string Approved = CurrentVersion + @"\Explorer\StartupApproved";
    private const string AppModel =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel";

    private static readonly Guid Startup = new("B97D20BB-F46A-4C97-BA10-5E3608430854");
    private static readonly Guid CommonStartup = new("82A5EA35-D9CD-47C5-9629-E15D2F714E6E");

    public required RegistryRoot User { get; init; }

    public required RegistryRoot Machine { get; init; }

    public required string? UserFolder { get; init; }

    public required string? MachineFolder { get; init; }

    public static StartupLocations ReadSystem() => new()
    {
        User = new RegistryRoot(RegistryHive.CurrentUser),
        Machine = new RegistryRoot(RegistryHive.LocalMachine),
        UserFolder = WindowsSystemLocations.Find(Startup),
        MachineFolder = WindowsSystemLocations.Find(CommonStartup),
    };

    /// <summary>Clé Run lue, jamais modifiée.</summary>
    public (RegistryRoot Root, string Path) RunKey(StartupSource source) => source switch
    {
        StartupSource.RegistryUser => (User, CurrentVersion + @"\Run"),
        StartupSource.RegistryMachine => (Machine, CurrentVersion + @"\Run"),
        StartupSource.RegistryMachine32 => (Machine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    /// <summary>Clé où Windows note qu'un programme est désactivé : la seule écrite pour ces sources.</summary>
    public (RegistryRoot Root, string Path) ApprovedKey(StartupSource source) => source switch
    {
        StartupSource.RegistryUser => (User, Approved + @"\Run"),
        StartupSource.RegistryMachine => (Machine, Approved + @"\Run"),
        StartupSource.RegistryMachine32 => (Machine, Approved + @"\Run32"),
        StartupSource.FolderUser => (User, Approved + @"\StartupFolder"),
        StartupSource.FolderMachine => (Machine, Approved + @"\StartupFolder"),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}
