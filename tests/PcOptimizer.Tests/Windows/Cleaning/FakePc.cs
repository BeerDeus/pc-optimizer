using System.IO;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Cleaning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;
using PcOptimizer.Windows.Safety;

namespace PcOptimizer.Tests.Windows.Cleaning;

/// <summary>
/// Emplacements système fictifs, tous dans le dossier temporaire du test : les vrais fichiers sont manipulés
/// par le vrai code, mais aucune vraie cible de nettoyage n'est accessible.
/// </summary>
internal sealed class FakePc : ISystemLocationsProvider, IDisposable
{
    public FakePc()
    {
        Locations = new()
        {
            SystemDrive = Folder.Path,
            WindowsDirectory = Folder.Folder("Windows"),
            ProgramFilesDirectories = [Folder.Folder("Program Files")],
            ProgramData = Folder.Folder("ProgramData"),
            UsersDirectory = Folder.Folder("Users"),
            UserProfile = Folder.Folder(@"Users\Zoé"),
            LocalAppData = Folder.Folder(@"Users\Zoé\AppData\Local"),
            RoamingAppData = Folder.Folder(@"Users\Zoé\AppData\Roaming"),
            AppDataDirectory = Folder.Folder(@"Users\Zoé\AppData\Local\PCOptimizer"),
        };
        Folder.Folder(@"Users\Zoé\AppData\Local\Temp");
        Engine = CreateEngine(Files);
    }

    public TempFolder Folder { get; } = new();

    public SystemLocations Locations { get; }

    public WindowsCleanupFileSystem Files { get; } = new();

    public CleanupEngine Engine { get; }

    public string Temp => Path.Combine(Locations.LocalAppData, "Temp");

    public SystemLocations Get() => Locations;

    public CleanupEngine CreateEngine(ICleanupFileSystem files) => new(files, new PathGuard(this, new WindowsPathResolver()), this, null, () => TimeSpan.FromHours(1));

    /// <summary>Crée un fichier dans le dossier Temp fictif, chemins longs compris.</summary>
    public string TempFile(string relative, string content = "contenu") => Write(Path.Combine(Temp, relative), content);

    public static string Write(string path, string content = "contenu")
    {
        Directory.CreateDirectory(ExtendedPath.Add(Path.GetDirectoryName(path)!));
        File.WriteAllText(ExtendedPath.Add(path), content);
        return path;
    }

    /// <summary>Vieillit un dossier et tout son contenu, date de changement NTFS comprise, sans traverser les liens.</summary>
    public static void MakeOld(string directory)
    {
        foreach (var entry in new DirectoryInfo(ExtendedPath.Add(directory)).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            if (entry is DirectoryInfo)
            {
                MakeOld(entry.FullName);
            }

            SetDates(entry.FullName, DateTime.UtcNow.AddDays(-30), alsoChangeTime: true);
        }
    }

    /// <param name="alsoChangeTime">Faux pour imiter un installateur, qui ne restaure que les dates visibles.</param>
    public static unsafe void SetDates(string path, DateTime date, bool alsoChangeTime)
    {
        using var handle = FileNative.CreateFile(
            ExtendedPath.Add(path),
            MoveNative.FileWriteAttributes | FileNative.FileReadAttributes,
            FileNative.ShareAll,
            0,
            FileNative.OpenExisting,
            FileNative.FlagBackupSemantics | FileNative.FlagOpenReparsePoint,
            0);
        Assert.False(handle.IsInvalid, path);
        var ticks = date.ToFileTimeUtc();

        // 0 = ne pas toucher à cette date, ni aux attributs.
        var info = new MoveNative.BasicInformation { Creation = ticks, LastWrite = ticks, Change = alsoChangeTime ? ticks : 0 };
        Assert.True(FileNative.SetFileInformationByHandle(
            handle, MoveNative.FileBasicInfo, &info, (uint)sizeof(MoveNative.BasicInformation)), path);
    }

    public void Dispose() => Folder.Dispose();
}
