using System.Runtime.InteropServices;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Windows.Safety;

/// <summary>Emplacements lus via l'API des dossiers connus, jamais via les variables d'environnement.</summary>
public sealed partial class WindowsSystemLocations : ISystemLocationsProvider
{
    private static readonly Guid UserProfiles = new("0762D272-C50A-4BB0-A382-697DCD729B80");
    private static readonly Guid Profile = new("5E6C858F-0E22-4760-9AFE-EA3317B67173");
    private static readonly Guid LocalAppData = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    private static readonly Guid RoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
    private static readonly Guid ProgramData = new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97");
    private static readonly Guid Windows = new("F38BF404-1D43-42F2-9305-67DE0B28FC23");
    private static readonly Guid[] ProgramFiles =
    [
        new("905E63B6-C1BF-494E-B29C-65B732D3D21A"), // ProgramFiles
        new("6D809377-6AF0-444B-8957-A3773F02200E"), // ProgramFilesX64
        new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"), // ProgramFilesX86
    ];

    private readonly Lazy<SystemLocations> _locations = new(Read);

    public SystemLocations Get() => _locations.Value;

    private static SystemLocations Read()
    {
        var windows = Require(Windows);
        var local = Require(LocalAppData);
        return new SystemLocations
        {
            SystemDrive = Path.GetPathRoot(windows) ?? throw new InvalidOperationException("Disque système introuvable."),
            WindowsDirectory = windows,
            ProgramFilesDirectories =
                [.. ProgramFiles.Select(Find).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            ProgramData = Require(ProgramData),
            UsersDirectory = Require(UserProfiles),
            UserProfile = Require(Profile),
            LocalAppData = local,
            RoamingAppData = Require(RoamingAppData),
            AppDataDirectory = Path.Combine(local, "PCOptimizer"),
            ExecutablePath = Environment.ProcessPath,
        };
    }

    private static string Require(Guid folder) =>
        Find(folder) ?? throw new InvalidOperationException("Un emplacement système est introuvable.");

    internal static string? Find(Guid folder)
    {
        // KF_FLAG_DONT_VERIFY : on veut l'emplacement enregistré même si le dossier est absent.
        var result = SHGetKnownFolderPath(in folder, 0x4000, 0, out var pointer);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(pointer) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);
}
