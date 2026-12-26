using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using PcOptimizer.Core.Moving;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Moving;

namespace PcOptimizer.Tests.Windows.Moving;

public class WindowsMoveFileSystemTests
{
    private const string Zone = ":Zone.Identifier";

    private readonly WindowsMoveFileSystem _files = new();

    [Fact]
    public void Copie_dates_attributs_et_flux_alternatifs()
    {
        using var temp = new TempFolder();
        var source = temp.File("été ☂.txt", "contenu accentué");
        File.WriteAllText(source + Zone, "[ZoneTransfer]\r\nZoneId=3");
        File.SetCreationTimeUtc(source, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        File.SetLastAccessTimeUtc(source, new DateTime(2002, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(source, new DateTime(2003, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        File.SetAttributes(source, FileAttributes.ReadOnly | FileAttributes.Hidden);
        var destination = temp.Combine("copie.txt");
        long copied = 0;

        FileFingerprint original;
        using (var pinned = _files.Open(source, PinMode.Read))
        {
            _files.CopyFile(pinned, destination, n => copied += n, default);
            original = pinned.ComputeFingerprint(null, default);
        }

        Assert.True(copied >= new FileInfo(source).Length);
        Assert.Equal(File.GetCreationTimeUtc(source), File.GetCreationTimeUtc(destination));
        Assert.Equal(new DateTime(2003, 2, 3, 4, 5, 6, DateTimeKind.Utc), File.GetLastWriteTimeUtc(destination));
        Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden, File.GetAttributes(destination) & (FileAttributes.ReadOnly | FileAttributes.Hidden));
        Assert.Equal("[ZoneTransfer]\r\nZoneId=3", File.ReadAllText(destination + Zone));
        using var copy = _files.Open(destination, PinMode.ReadFromDisk);
        var fingerprint = copy.ComputeFingerprint(null, default);
        Assert.NotNull(fingerprint.Streams);
        Assert.True(fingerprint.Matches(original));
    }

    [Fact]
    public void Un_flux_alternatif_different_change_l_empreinte()
    {
        using var temp = new TempFolder();
        var left = temp.File("a.txt");
        var right = temp.File("b.txt");
        File.WriteAllText(left + Zone, "3");
        File.WriteAllText(right + Zone, "4");
        Assert.False(Fingerprint(left, PinMode.Read).Matches(Fingerprint(right, PinMode.Read)));
        Assert.Equal(1, _files.Probe(left).AlternateStreamBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(1024 * 1024)]
    [InlineData((1024 * 1024) + 1)]
    [InlineData((3 * 1024 * 1024) + 777)]
    public void Relecture_directe_du_disque_identique_pour_toute_taille(int size)
    {
        using var temp = new TempFolder();
        var path = temp.Combine("données.bin");
        var bytes = new byte[size];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        foreach (var mode in new[] { PinMode.Read, PinMode.ReadFromDisk, PinMode.Delete })
        {
            using var pinned = _files.Open(path, mode);
            var fingerprint = pinned.ComputeFingerprint(null, default);
            Assert.Equal(mode == PinMode.ReadFromDisk, pinned.IsReadFromDisk);
            Assert.Equal(size, fingerprint.Size);
            Assert.Equal(expected, fingerprint.Sha256, ignoreCase: true);
        }
    }

    [Fact]
    public void Droits_explicites_reportes_et_droits_herites_laisses_au_nouveau_parent()
    {
        using var temp = new TempFolder();
        var guests = new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null);
        var source = temp.File("source\\a.txt");
        temp.Folder("cible");
        var security = new FileInfo(source).GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(guests, FileSystemRights.ReadData, AccessControlType.Allow));
        new FileInfo(source).SetAccessControl(security);
        var destination = temp.Combine("cible", "a.txt");
        Copy(source, destination);
        Assert.Equal(ExplicitRules(new FileInfo(source).GetAccessControl()), ExplicitRules(new FileInfo(destination).GetAccessControl()));
        Assert.Contains(ExplicitRules(new FileInfo(destination).GetAccessControl()), r => r.StartsWith(guests.Value, StringComparison.Ordinal));
        Assert.False(new FileInfo(destination).GetAccessControl().AreAccessRulesProtected);
    }

    [Fact]
    public void Dossier_aux_droits_proteges_et_dates()
    {
        using var temp = new TempFolder();
        var source = new DirectoryInfo(temp.Folder("source"));
        var destination = new DirectoryInfo(temp.Folder("cible"));
        temp.File("cible\\enfant.txt");
        var security = source.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        source.SetAccessControl(security);
        source.Attributes |= FileAttributes.Hidden;
        source.LastWriteTimeUtc = new DateTime(2004, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        _files.CopyDirectoryMetadata(source.FullName, destination.FullName);
        destination.Refresh();
        Assert.True(destination.GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(ExplicitRules(source.GetAccessControl()), ExplicitRules(destination.GetAccessControl()));
        Assert.Equal(new DateTime(2004, 5, 6, 7, 8, 9, DateTimeKind.Utc), destination.LastWriteTimeUtc);
        Assert.True(destination.Attributes.HasFlag(FileAttributes.Hidden | FileAttributes.Directory));
    }

    [Fact]
    public void Chemin_de_plus_de_260_caracteres()
    {
        using var temp = new TempFolder();
        var folder = temp.Path;
        for (var i = 0; i < 6; i++)
        {
            folder = folder + '\\' + new string((char)('a' + i), 60);
            _files.CreateDirectory(folder);
        }

        var source = folder + @"\source.txt";
        Assert.True(source.Length > 300);
        _files.WriteNewFile(source, "long"u8);
        Copy(source, folder + @"\copie.txt");
        Assert.Equal(["copie.txt", "source.txt"], _files.List(folder).Select(e => e.Name).Order(StringComparer.Ordinal));
        _files.CopyDirectoryMetadata(folder, folder);
        _files.Rename(folder + @"\copie.txt", folder + @"\renommé.txt");
        Assert.Equal(4, _files.Find(folder + @"\renommé.txt")?.Size);
        Delete(folder + @"\renommé.txt");
        Assert.Null(_files.Find(folder + @"\renommé.txt"));
    }

    [Fact]
    public void Aucune_operation_n_ecrase()
    {
        using var temp = new TempFolder();
        var kept = temp.File("gardé.txt", "précieux");
        var other = temp.File("autre.txt", "autre");
        var folder = temp.Folder("dossier");
        var secondFolder = temp.Folder("dossier 2");
        AssertTaken(() => Copy(other, kept));
        AssertTaken(() => _files.WriteNewFile(kept, "x"u8));
        AssertTaken(() => _files.Rename(other, kept));
        AssertTaken(() => _files.Rename(other, folder));
        AssertTaken(() => _files.Rename(folder, secondFolder));
        AssertTaken(() => _files.CreateDirectory(folder));
        AssertTaken(() => _files.CreateDirectory(kept));
        Assert.Equal("précieux", File.ReadAllText(kept));
        Assert.Equal("autre", File.ReadAllText(other));

        static void AssertTaken(Action action) =>
            Assert.Equal(MoveErrorKind.NameTaken, Assert.Throws<MoveIOException>(action).Kind);
    }

    [Fact]
    public void Copie_annulee_en_cours()
    {
        using var temp = new TempFolder();
        var source = temp.Combine("gros.bin");
        File.WriteAllBytes(source, new byte[16 * 1024 * 1024]);
        using var cancellation = new CancellationTokenSource();
        using var pinned = _files.Open(source, PinMode.Read);
        Assert.ThrowsAny<OperationCanceledException>(
            () => _files.CopyFile(pinned, temp.Combine("copie.bin"), _ => cancellation.Cancel(), cancellation.Token));
        Assert.Equal(16 * 1024 * 1024, new FileInfo(source).Length);
    }

    [Fact]
    public void Erreur_dans_le_rappel_de_progression_relancee()
    {
        using var temp = new TempFolder();
        using var pinned = _files.Open(temp.File("a.txt"), PinMode.Read);
        Assert.Throws<InvalidOperationException>(
            () => _files.CopyFile(pinned, temp.Combine("b.txt"), _ => throw new InvalidOperationException("test"), default));
    }

    [Fact]
    public void Junction_creee_suivie_puis_retiree_sans_toucher_sa_cible()
    {
        using var temp = new TempFolder();
        var target = temp.Folder("cible été");
        var kept = temp.File("cible été\\précieux.txt", "précieux");
        var link = temp.Combine("lien");
        _files.CreateDirectory(link);
        _files.SetJunction(link, target);

        var entry = _files.Find(link);
        Assert.True(entry is { IsLink: true, IsDirectory: true });
        Assert.Equal(target, entry!.LinkTarget, ignoreCase: true);
        Assert.Equal("précieux", File.ReadAllText(Path.Combine(link, "précieux.txt")));
        Assert.Contains(_files.List(temp.Path), e => e is { Name: "lien", IsLink: true });

        using (var pinned = _files.Open(link, PinMode.Delete))
        {
            Assert.Equal(link, pinned.FinalPath, ignoreCase: true);
            pinned.Delete();
        }

        Assert.Null(_files.Find(link));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Junction_refusee_sur_un_dossier_non_vide()
    {
        using var temp = new TempFolder();
        var file = temp.File("plein\\a.txt");
        Assert.Throws<MoveIOException>(() => _files.SetJunction(temp.Combine("plein"), temp.Folder("cible")));
        Assert.True(File.Exists(file));
        Assert.False(_files.Find(temp.Combine("plein"))!.IsLink);
    }

    [Fact]
    public void Suppression_d_un_fichier_en_lecture_seule_avec_flux_apres_lecture()
    {
        // Cas courant : tout fichier téléchargé porte un flux « Zone.Identifier ».
        using var temp = new TempFolder();
        var path = temp.File("téléchargé.exe");
        File.WriteAllText(path + Zone, "3");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        using (var pinned = _files.Open(path, PinMode.Delete))
        {
            Assert.Single(pinned.ComputeFingerprint(null, default).Streams!);
            pinned.Delete();
        }

        Assert.Null(_files.Find(path));
    }

    [Fact]
    public void Dossier_non_vide_jamais_supprime()
    {
        using var temp = new TempFolder();
        var file = temp.File("dossier\\a.txt");
        using (var pinned = _files.Open(temp.Combine("dossier"), PinMode.Delete))
        {
            Assert.Equal(MoveErrorKind.NotEmpty, Assert.Throws<MoveIOException>(pinned.Delete).Kind);
        }

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Verrou_reel_detecte_avec_le_nom_du_programme()
    {
        using var temp = new TempFolder();
        var path = temp.File("ouvert.txt");
        using var user = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        Assert.Equal(MoveErrorKind.InUse, _files.Probe(path).Problem);
        foreach (var mode in new[] { PinMode.Read, PinMode.Delete })
        {
            Assert.Equal(MoveErrorKind.InUse, Assert.Throws<MoveIOException>(() => _files.Open(path, mode).Dispose()).Kind);
        }

        // Le programme est celui qui exécute ce test : seul son nom exact dépend de la machine.
        Assert.NotEmpty(new WindowsFileUserInspector().FindPrograms([path]));
    }

    [Fact]
    public void Aucun_programme_sur_un_fichier_libre()
    {
        using var temp = new TempFolder();
        Assert.Empty(new WindowsFileUserInspector().FindPrograms([temp.File("libre.txt")]));
        Assert.Empty(new WindowsFileUserInspector().FindPrograms([]));
    }

    [Fact]
    public void Pendant_une_relecture_personne_ne_peut_modifier()
    {
        using var temp = new TempFolder();
        var path = temp.File("tenu.txt");
        using (_files.Open(path, PinMode.ReadFromDisk))
        {
            Assert.Equal("contenu", File.ReadAllText(path));
            Assert.Throws<IOException>(() => File.WriteAllText(path, "autre"));
            Assert.Throws<IOException>(() => File.Delete(path));
        }

        File.WriteAllText(path, "autre");
    }

    [Fact]
    public void Hardlinks_comptes_et_identites()
    {
        using var temp = new TempFolder();
        var path = temp.File("a.txt");
        var second = temp.File("b.txt");
        Assert.Equal(1, _files.Probe(path).LinkCount);
        using var one = _files.Open(path, PinMode.Read);
        using var again = _files.Open(path, PinMode.Read);
        using var other = _files.Open(second, PinMode.Read);
        Assert.Equal(one.Identity, again.Identity);
        Assert.NotEqual(one.Identity, other.Identity);
    }

    [Fact]
    public void Volume_reel_et_lettre_absente()
    {
        using var temp = new TempFolder();
        var volume = _files.GetVolume(temp.Path);
        Assert.NotNull(volume);
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", volume!.Serial);
        Assert.True(volume.FreeBytes > 0);
        Assert.True(volume.ClusterSize >= 512);
        Assert.False(string.IsNullOrEmpty(volume.FileSystem));
        Assert.True(_files.CanCreateIn(temp.Path));

        var used = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var free = Enumerable.Range('E', 'Z' - 'E' + 1).Select(c => (char)c).First(c => !used.Contains(c));
        Assert.Null(_files.GetVolume($@"{free}:\Perso"));
        Assert.Null(_files.Find($@"{free}:\Perso\a.txt"));
    }

    [Theory]
    [InlineData(0x0000_0020, 0u, false, false, false)]
    [InlineData(0x0040_0020, 0u, false, true, false)]
    [InlineData(0x0004_0020, 0u, false, true, false)]
    [InlineData(0x0010_0020, 0u, false, true, false)]
    [InlineData(0x0000_1020, 0u, false, true, false)]
    [InlineData(0x0000_0420, 0x9000_601Au, false, true, false)]
    [InlineData(0x0000_0410, 0xA000_0003u, true, false, false)]
    [InlineData(0x0000_0420, 0xA000_000Cu, true, false, false)]
    [InlineData(0x0000_0420, 0x8000_0013u, false, false, true)]
    public void Classement_des_attributs_et_balises(int attributes, uint tag, bool link, bool cloud, bool special)
    {
        var entry = WindowsPinnedItem.Describe("x", (FileAttributes)attributes, tag, 1, DateTime.UnixEpoch);
        Assert.Equal((link, cloud, special), (entry.IsLink, entry.IsCloud, entry.IsSpecial));
    }

    private void Copy(string source, string destination)
    {
        using var pinned = _files.Open(source, PinMode.Read);
        _files.CopyFile(pinned, destination, null, default);
    }

    private void Delete(string path)
    {
        using var pinned = _files.Open(path, PinMode.Delete);
        pinned.Delete();
    }

    private FileFingerprint Fingerprint(string path, PinMode mode)
    {
        using var pinned = _files.Open(path, mode);
        return pinned.ComputeFingerprint(null, default);
    }

    private static List<string> ExplicitRules(FileSystemSecurity security) =>
        [.. security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(r => $"{r.IdentityReference.Value} {r.AccessControlType} {(int)r.FileSystemRights:X} {r.InheritanceFlags} {r.PropagationFlags}")
            .Order(StringComparer.Ordinal)];
}
