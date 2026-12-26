using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Scanning;
using PcOptimizer.Windows.Common;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;
using PcOptimizer.Windows.Scanning;

namespace PcOptimizer.Tests.Windows.Scanning;

public partial class WindowsScanningTests
{
    private const int Mo = 1024 * 1024;

    [Fact]
    public void Les_trois_methodes_donnent_la_meme_liste()
    {
        using var temp = new TempFolder();
        temp.File("été à la mer.txt", new string('x', 100_000));
        temp.File("petit.txt", "abc");
        temp.Folder("Sous dossier");
        temp.Junction("lien", temp.Combine("Sous dossier"));
        File.SetAttributes(temp.Combine("petit.txt"), FileAttributes.Hidden | FileAttributes.System);
        var expected = File.GetLastWriteTimeUtc(temp.Combine("petit.txt"));

        foreach (var method in Enum.GetValues<ListingMethod>())
        {
            var entries = WindowsDirectoryEnumerator.List(temp.Path, method).ToDictionary(e => e.Name);

            Assert.Equal(["Sous dossier", "lien", "petit.txt", "été à la mer.txt"], entries.Keys.Order(StringComparer.Ordinal));
            var large = entries["été à la mer.txt"];
            Assert.Equal(100_000, large.LogicalSize);
            Assert.InRange(large.SizeOnDisk, 1, 200_000);
            Assert.True(entries["petit.txt"] is { IsHidden: true, IsSystem: true, LogicalSize: 3, IsDirectory: false, IsCloudOnly: false });
            Assert.Equal(expected, entries["petit.txt"].LastWrite.UtcDateTime);
            Assert.True(entries["Sous dossier"] is { IsDirectory: true, IsLink: false, SizeOnDisk: 0 });
            Assert.True(entries["lien"] is { IsDirectory: true, IsLink: true });
            Assert.Equal(method == ListingMethod.IdBoth, large.FileId != 0);
        }
    }

    [Fact]
    public void Un_dossier_plus_grand_que_le_tampon_est_lu_en_entier()
    {
        using var temp = new TempFolder();
        var expected = Enumerable.Range(0, 1500).Select(i => $"{new string('n', 60)}-{i:0000}.txt").ToList();
        expected.ForEach(name => File.WriteAllBytes(temp.Combine(name), []));

        foreach (var method in Enum.GetValues<ListingMethod>())
        {
            Assert.Equal(expected, WindowsDirectoryEnumerator.List(temp.Path, method).Select(e => e.Name).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Un_dossier_vide_ou_une_racine_se_listent()
    {
        using var temp = new TempFolder();
        Assert.All(Enum.GetValues<ListingMethod>(), m => Assert.Empty(WindowsDirectoryEnumerator.List(temp.Path, m)));

        // Lecture seule de la racine du disque système.
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Contains(new WindowsDirectoryEnumerator().List(root), e => e.IsDirectory && e.Name.Equals("Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Un_dossier_devenu_junction_est_refuse()
    {
        using var temp = new TempFolder();
        temp.File("cible\\a.txt");
        var link = temp.Junction("lien", temp.Combine("cible"));
        Assert.Throws<IOException>(() => new WindowsDirectoryEnumerator().List(link));
    }

    [Fact]
    public void Un_dossier_absent_est_signale()
    {
        using var temp = new TempFolder();
        Assert.Throws<FileNotFoundException>(() => new WindowsDirectoryEnumerator().List(temp.Combine("absent")));
    }

    [Fact]
    public async Task Une_junction_en_boucle_n_est_pas_suivie()
    {
        using var temp = new TempFolder();
        temp.File("a\\b\\donnees.bin", new string('x', 50_000));
        temp.Junction("a\\b\\boucle", temp.Path);

        var result = await Scan(temp.Path);

        Assert.Equal(1, result.TotalFiles);
        Assert.InRange(result.TotalSizeOnDisk, 1, 200_000);
        Assert.Empty(result.Root.Children.Single().Children.Single().Children);
    }

    [Fact]
    public async Task Un_vrai_hardlink_est_compte_une_seule_fois()
    {
        using var temp = new TempFolder();
        var original = temp.Combine(temp.Folder("a"), "original.bin");
        File.WriteAllBytes(original, new byte[2 * Mo]);
        var link = Path.Combine(temp.Folder("b"), "lien.bin");
        Assert.True(CreateHardLink(link, original, 0), new Win32Exception(Marshal.GetLastPInvokeError()).Message);

        var result = await Scan(temp.Path);

        Assert.Equal(2, result.TotalFiles);
        Assert.InRange(result.TotalSizeOnDisk, 2 * Mo, (2 * Mo) + 100_000);
        Assert.InRange(result.HardlinkSavedBytes, 2 * Mo, (2 * Mo) + 100_000);
        Assert.Equal(original, Assert.Single(result.Files).Path, ignoreCase: true);
        Assert.Equal(new WindowsSafeFileReader().ReadStamp(link)!.Value.FileId, result.Files[0].FileId);
    }

    [SkippableFact]
    public async Task Un_fichier_sparse_compte_pour_sa_place_reelle()
    {
        using var temp = new TempFolder();
        using (var stream = new FileStream(temp.Combine("creux.bin"), FileMode.CreateNew))
        {
            const uint setSparse = 0x900C4;
            Skip.IfNot(DeviceIoControl(stream.SafeFileHandle, setSparse, 0, 0, 0, 0, out _, 0), "Fichiers sparse non gérés ici.");
            stream.SetLength(50 * Mo);
        }

        var file = Assert.Single((await Scan(temp.Path)).Files);
        Assert.Equal(50 * Mo, file.LogicalSize);
        Assert.InRange(file.SizeOnDisk, 0, Mo);
    }

    [SkippableFact]
    public async Task Un_fichier_compresse_compte_pour_sa_place_reelle()
    {
        using var temp = new TempFolder();
        using (var stream = new FileStream(temp.Combine("compressé.bin"), FileMode.CreateNew, FileAccess.ReadWrite))
        {
            Skip.IfNot(SetCompression(stream.SafeFileHandle), "Compression NTFS non gérée ici.");
            stream.Write(new byte[4 * Mo]);
            stream.Flush(flushToDisk: true);
        }

        var file = Assert.Single((await Scan(temp.Path)).Files);
        Assert.Equal(4 * Mo, file.LogicalSize);
        Assert.InRange(file.SizeOnDisk, 0, 2 * Mo);
    }

    [Fact]
    public async Task Un_chemin_de_plus_de_260_caracteres_est_analyse()
    {
        using var temp = new TempFolder();
        var folder = temp.Combine([.. Enumerable.Repeat(new string('é', 60), 6)]);
        Directory.CreateDirectory(ExtendedPath.Add(folder));
        var path = Path.Combine(folder, "fin.bin");
        File.WriteAllBytes(ExtendedPath.Add(path), new byte[2 * Mo]);

        var file = Assert.Single((await Scan(temp.Path)).Files);
        Assert.True(file.Path.Length > 260);
        Assert.Equal(path, file.Path, ignoreCase: true);
        using var stream = new WindowsSafeFileReader().OpenRead(file.Path);
        Assert.Equal(2 * Mo, stream.Length);
    }

    [SkippableFact]
    public async Task Un_dossier_refuse_est_compte_et_les_autres_sont_lus()
    {
        using var temp = new TempFolder();
        temp.File("privé\\secret.txt");
        temp.File("public\\a.txt");
        var folder = new DirectoryInfo(temp.Combine("privé"));
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = folder.GetAccessControl();
        security.AddAccessRule(rule);
        folder.SetAccessControl(security);
        try
        {
            Skip.IfNot(IsDenied(folder.FullName), "Ce compte passe outre les refus d'accès.");
            var result = await Scan(temp.Path);
            Assert.Equal((1, 1), (result.DeniedFolders, result.TotalFiles));
            Assert.Equal("privé", result.Root.Children.Single(c => c.AccessDenied).Name);
        }
        finally
        {
            security.RemoveAccessRule(rule);
            folder.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task Un_dossier_de_Windows_se_lit_sans_erreur()
    {
        // Lecture seule : tailles et noms, aucun fichier n'est ouvert.
        var result = await Scan(Path.Combine(Environment.SystemDirectory, "drivers"));
        Assert.True(result.TotalFiles > 0);
        Assert.True(result.TotalSizeOnDisk > 0);
    }

    [Fact]
    public void Un_fichier_hors_ligne_est_signale_et_jamais_ouvert()
    {
        using var temp = new TempFolder();
        var path = temp.File("hors ligne.txt");
        File.SetAttributes(path, FileAttributes.Offline);

        Assert.True(new WindowsDirectoryEnumerator().List(temp.Path).Single().IsCloudOnly);
        var reader = new WindowsSafeFileReader();
        Assert.Throws<IOException>(() => reader.OpenRead(path));
        Assert.Null(reader.ReadStamp(path));
    }

    [Fact]
    public void Le_lecteur_donne_le_contenu_et_l_etat_du_fichier()
    {
        using var temp = new TempFolder();
        var path = temp.File("à lire.txt", "contenu accentué");
        var reader = new WindowsSafeFileReader();
        using (var stream = reader.OpenRead(path))
        using (var text = new StreamReader(stream))
        {
            Assert.False(stream.CanWrite);
            Assert.Equal("contenu accentué", text.ReadToEnd());
        }

        var stamp = reader.ReadStamp(path)!.Value;
        var listed = new WindowsDirectoryEnumerator().List(temp.Path).Single();
        Assert.Equal(new FileInfo(path).Length, stamp.LogicalSize);
        Assert.Equal((listed.FileId, listed.LastWrite), (stamp.FileId, stamp.LastWrite));
        Assert.NotEqual(0UL, stamp.FileId);
    }

    [Fact]
    public void Le_lecteur_refuse_ce_qui_n_est_pas_un_fichier_disponible()
    {
        using var temp = new TempFolder();
        temp.File("cible\\a.txt");
        var link = temp.Junction("lien", temp.Combine("cible"));
        var locked = temp.File("verrouillé.txt");
        using var user = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var reader = new WindowsSafeFileReader();

        Assert.Throws<IOException>(() => reader.OpenRead(locked));
        Assert.Throws<FileNotFoundException>(() => reader.OpenRead(temp.Combine("absent.txt")));

        // Dossier et junction : selon Windows, refus d'accès dès l'ouverture ou refus par nos propres contrôles.
        foreach (var path in new[] { link, temp.Combine("cible") })
        {
            Assert.True(Record.Exception(() => reader.OpenRead(path)) is IOException or UnauthorizedAccessException);
            Assert.Null(reader.ReadStamp(path));
        }
    }

    [SkippableFact]
    public void Un_lien_symbolique_vers_un_fichier_n_est_pas_suivi()
    {
        using var temp = new TempFolder();
        var target = temp.File("cible.txt");
        var link = temp.Combine("lien.txt");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Skip.If(true, "Création de liens symboliques non autorisée : " + e.Message);
        }

        Assert.True(new WindowsDirectoryEnumerator().List(temp.Path).Single(e => e.Name == "lien.txt").IsLink);
        Assert.Throws<IOException>(() => new WindowsSafeFileReader().OpenRead(link));
        Assert.Null(new WindowsSafeFileReader().ReadStamp(link));
    }

    [Fact]
    public async Task Les_doublons_reels_sont_trouves_sans_les_hardlinks()
    {
        using var temp = new TempFolder();
        var content = new byte[2 * Mo];
        new Random(1).NextBytes(content);
        var first = temp.Combine("a.bin");
        var second = temp.Combine("b.bin");
        File.WriteAllBytes(first, content);
        File.WriteAllBytes(second, content);
        Assert.True(CreateHardLink(temp.Combine("c.bin"), first, 0));
        content[Mo] ^= 1;
        File.WriteAllBytes(temp.Combine("d.bin"), content);

        var scan = await Scan(temp.Path);
        var reader = new WindowsSafeFileReader();
        var groups = await new DuplicateFinder(reader, reader, _ => false).FindAsync(scan.Files, null, CancellationToken.None);

        Assert.Equal([first, second], Assert.Single(groups).Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Le_mode_OneDrive_du_thread_est_remis_apres_la_liste()
    {
        using var temp = new TempFolder();
        const sbyte disguise = 1;
        var initial = ScanningNative.RtlSetThreadPlaceholderCompatibilityMode(disguise);
        Assert.True(initial >= 0);
        _ = new WindowsDirectoryEnumerator().List(temp.Path);
        Assert.Equal(disguise, ScanningNative.RtlSetThreadPlaceholderCompatibilityMode(initial));
    }

    [Theory]
    [InlineData("shell:startup")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("C:\\pcopt-inexistant\\\" /root,C:\\")]
    [InlineData(@"C:\pcopt-inexistant\x.txt")]
    public async Task L_Explorateur_n_est_pas_ouvert_pour_un_element_inconnu(string path) =>
        Assert.False(await new WindowsShellOpener().ShowInExplorer(path));

    private static Task<ScanResult> Scan(string root) =>
        new DiskScanner(new WindowsDirectoryEnumerator()).ScanAsync(new() { Root = root }, null, CancellationToken.None);

    private static bool IsDenied(string folder)
    {
        try
        {
            _ = Directory.GetFileSystemEntries(folder);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static unsafe bool SetCompression(SafeFileHandle file)
    {
        const uint setCompression = 0x9C040;
        ushort defaultFormat = 1;
        return DeviceIoControl(file, setCompression, (nint)(&defaultFormat), sizeof(ushort), 0, 0, out _, 0);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string link, string existing, nint security);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle file, uint code, nint input, uint inputSize, nint output, uint outputSize, out uint returned, nint overlapped);
}
