using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.App.Support;

/// <summary>Résultat d'analyse inventé, cohérent avec <see cref="FakePcs.SlowAndFull"/> : 447 Go occupés sur 465.</summary>
internal static class FakeScans
{
    private const long Mo = 1024L * 1024;
    private const long Go = 1024 * Mo;
    private static readonly DateTimeOffset Recent = new(2026, 2, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = new(2021, 8, 3, 18, 0, 0, TimeSpan.Zero);

    public static ScanResult FullDisk { get; } = Build();

    public static IReadOnlyList<DuplicateGroup> Duplicates { get; } =
    [
        new("a1", 2150 * Mo, [File(@"C:\Users\Camille\Videos\Vacances en Bretagne 2019.mp4", 2150, Old), File(@"C:\Users\Camille\Desktop\À trier\Vacances en Bretagne 2019.mp4", 2150, Old)]),
        new("b2", 340 * Mo, [File(@"C:\Users\Camille\Downloads\installation-logiciel-comptabilité-version-complète.exe", 340, Old), File(@"C:\Users\Camille\Downloads\installation-logiciel-comptabilité-version-complète (1).exe", 340, Old), File(@"C:\Users\Camille\Documents\installation.exe", 340, Recent)]),
    ];

    private static ScanResult Build()
    {
        var root = new FolderNode { Name = @"C:\", OwnFilesSize = 9 * Go };
        Add(root, "Users", 0,
            ("Camille", null), ("Public", 700 * Mo));
        var camille = root.Children[0].Children[0];
        Add(camille, "Videos", 12 * Go, ("Camescope", 74 * Go), ("Montages", 21 * Go), ("Séries", 9 * Go));
        Add(camille, "Pictures", 3 * Go, ("2018", 14 * Go), ("2019", 22 * Go), ("2020", 11 * Go), ("Téléphone de Camille, sauvegarde complète", 18 * Go));
        Add(camille, "AppData", 0, ("Local", 31 * Go), ("Roaming", 6 * Go));
        Add(camille, "Downloads", 17 * Go);
        Add(camille, "Documents", 8 * Go, ("Comptabilité", 900 * Mo));
        Add(camille, "Music", 5 * Go);
        Add(root, "Program Files (x86)", 200 * Mo, ("Steam", 58 * Go), ("Adobe", 7 * Go));
        Add(root, "Program Files", 100 * Mo, ("WindowsApps", 12 * Go), ("LibreOffice", 900 * Mo));
        Add(root, "Windows", 2 * Go, ("WinSxS", 11 * Go), ("System32", 9 * Go), ("Installer", 4 * Go), ("SoftwareDistribution", 3 * Go));
        Add(root, "ProgramData", 4 * Go);
        for (var i = 1; i <= 12; i++)
        {
            Add(root, $"Dossier {i}", 20 * Mo);
        }

        Total(root);
        return new ScanResult
        {
            Root = root,
            Files =
            [
                File(@"C:\hiberfil.sys", 1640, Recent),
                File(@"C:\pagefile.sys", 4860, Recent),
                File(@"C:\Users\Camille\Videos\Camescope\Mariage Julie et Karim, rushs.mov", 18_400, Old),
                File(@"C:\Users\Camille\Videos\Camescope\Anniversaire 2017.avi", 9200, Old),
                File(@"C:\Users\Camille\Pictures\Téléphone de Camille, sauvegarde complète\archive.zip", 7100, Old),
                File(@"C:\Users\Camille\Videos\Vacances en Bretagne 2019.mp4", 2150, Old),
                File(@"C:\Users\Camille\Downloads\Windows10.iso", 4600, Recent),
                File(@"C:\Users\Camille\AppData\Local\Temp\installation.tmp", 512, Old),
            ],
            TotalFiles = 384_210,
            TotalSizeOnDisk = root.SizeOnDisk,
            CloudOnlyLogicalBytes = 23 * Go,
            DeniedFolders = 14,
            VolumeUsedBytes = 447 * Go,
            Elapsed = TimeSpan.FromSeconds(96),
        };
    }

    private static void Add(FolderNode parent, string name, long ownFiles, params (string Name, long? Size)[] children)
    {
        var folder = new FolderNode { Name = name, Parent = parent, OwnFilesSize = ownFiles };
        parent.Children.Add(folder);
        foreach (var child in children)
        {
            folder.Children.Add(new FolderNode { Name = child.Name, Parent = folder, OwnFilesSize = child.Size ?? 0 });
        }
    }

    private static long Total(FolderNode folder) =>
        folder.SizeOnDisk = folder.OwnFilesSize + folder.Children.Sum(Total);

    private static ScannedFile File(string path, long megabytes, DateTimeOffset date) =>
        new(path, megabytes * Mo, megabytes * Mo, date, 0, IsCloudOnly: false);
}
