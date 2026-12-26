using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Tests.Core.Safety;

public class PathGuardTests
{
    private readonly FakeResolver _resolver = new();

    private PathGuard Guard => new(new FakeLocations(), _resolver);

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\System32")]
    [InlineData(@"C:/Windows/System32")]
    [InlineData(@"\\?\C:\Windows\System32")]
    [InlineData(@"C:\\Windows")]
    [InlineData(@"C:\WINDOWS\Temp\a.tmp")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\ProgramData\Microsoft")]
    [InlineData(@"C:\Recovery\WindowsRE")]
    [InlineData(@"C:\EFI\Boot")]
    [InlineData(@"C:\Boot")]
    [InlineData(@"C:\System Volume Information")]
    [InlineData(@"C:\$Recycle.Bin")]
    [InlineData(@"C:\$WINDOWS.~BT\Sources")]
    [InlineData(@"C:\$WinREAgent")]
    [InlineData(@"C:\Windows.old\Users\Zoé")]
    [InlineData(@"D:\Windows")]
    [InlineData(@"D:\Program Files\Jeu")]
    [InlineData(@"D:\WindowsApps\x")]
    [InlineData(@"D:\Jeux\WindowsApps")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"D:\pagefile.sys")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"C:\swapfile.sys")]
    [InlineData(@"C:\bootmgr")]
    [InlineData(@"C:\Users\Zoé\AppData")]
    [InlineData(@"C:\Users\Zoé\AppData\Local\Temp")]
    [InlineData(@"C:\Users\Zoé\appdata\Roaming\Thunderbird")]
    [InlineData(@"C:\Users\Paul\AppData\Local")]
    [InlineData(@"D:\Users\Paul\AppData\Local")]
    [InlineData(@"C:\Users\Paul")]
    [InlineData(@"C:\Users\Paul\Documents")]
    [InlineData(@"D:\Users\Paul\Documents")]
    [InlineData(@"C:\Users\Public\Documents")]
    [InlineData(@"C:\Users\Zoé\NTUSER.DAT")]
    [InlineData(@"C:\Users\Zoé\ntuser.dat.LOG1")]
    [InlineData(@"C:\Users\Zoé")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    public void Liste_noire_refusee_comme_source_et_destination(string path)
    {
        Assert.False(Guard.CheckMoveSource(path).IsAllowed);
        Assert.False(Guard.CheckMoveDestination(path).IsAllowed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Documents")]
    [InlineData(@"\Windows")]
    [InlineData(@"C:")]
    [InlineData(@"C:Windows")]
    [InlineData(@"C:\Données\..\Windows")]
    [InlineData(@"C:\Données\.\x")]
    [InlineData(@"C:\Windows.")]
    [InlineData(@"C:\Windows \System32")]
    [InlineData(@"C:\Données\fichier.txt:flux")]
    [InlineData(@"C:\Données::$INDEX_ALLOCATION")]
    [InlineData(@"\\serveur\partage\x")]
    [InlineData(@"\\?\UNC\serveur\partage")]
    [InlineData(@"\\.\C:\Windows")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume1\Windows")]
    [InlineData(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\x")]
    [InlineData(@"C:\Données\NUL")]
    [InlineData(@"C:\Données\com1.txt")]
    [InlineData(@"C:\Données\*")]
    [InlineData("C:\\Données\\a\0b")]
    public void Chemin_ambigu_toujours_refuse(string? path)
    {
        Assert.Equal(GuardReason.InvalidPath, Guard.CheckMoveSource(path!).Reason);
        Assert.Equal(GuardReason.InvalidPath, Guard.CheckMoveDestination(path!).Reason);
        foreach (var category in Enum.GetValues<CleanupCategoryId>())
        {
            Assert.False(Guard.CheckCleanup(category, path!).IsAllowed);
            Assert.False(Guard.CheckCleanupHandlePath(category, path!).IsAllowed);
        }
    }

    [Theory]
    [InlineData(@"C:\Users\Zoé\Documents")]
    [InlineData(@"C:\Users\Zoé\Vidéos\été 2024\film.mkv")]
    [InlineData(@"C:\Users\Public\Vidéos\film.mkv")]
    [InlineData(@"C:\Données")]
    [InlineData(@"C:\WindowsPhotos")]
    [InlineData(@"C:\Program Filesx\a")]
    [InlineData(@"D:\Mes documents\Windows\notes.txt")]
    [InlineData(@"D:\Documents")]
    public void Dossiers_personnels_acceptes(string path)
    {
        Assert.True(Guard.CheckMoveSource(path).IsAllowed);
        Assert.True(Guard.CheckMoveDestination(path).IsAllowed);
    }

    [Fact]
    public void Junction_vers_un_dossier_systeme_refusee()
    {
        _resolver.Links[@"C:\Données\lien"] = @"C:\Windows";
        Assert.Equal(GuardReason.SystemFolder, Guard.CheckMoveSource(@"C:\Données\lien\System32").Reason);
        Assert.Equal(GuardReason.SystemFolder, Guard.CheckMoveDestination(@"C:\Données\lien\x").Reason);
    }

    [Fact]
    public void Nom_court_8_3_resolu_puis_refuse()
    {
        _resolver.Links[@"C:\PROGRA~1"] = @"C:\Program Files";
        Assert.Equal(GuardReason.SystemFolder, Guard.CheckMoveSource(@"C:\PROGRA~1\App").Reason);
    }

    [Fact]
    public void Resolution_impossible_vaut_refus()
    {
        _resolver.Links[@"C:\Données\mystère"] = null;
        Assert.Equal(GuardReason.UnresolvablePath, Guard.CheckMoveSource(@"C:\Données\mystère").Reason);
        Assert.Equal(GuardReason.UnresolvablePath, Guard.CheckMoveDestination(@"C:\Données\mystère").Reason);
    }

    [Fact]
    public void Resolution_vers_le_reseau_refusee()
    {
        _resolver.Links[@"C:\Données\nas"] = @"\\serveur\partage";
        Assert.False(Guard.CheckMoveSource(@"C:\Données\nas\x").IsAllowed);
    }

    [Fact]
    public void AppData_deporte_par_junction_reste_protege_a_son_emplacement_reel()
    {
        _resolver.Links[@"C:\Users\Zoé\AppData\Local"] = @"D:\Déporté";
        Assert.Equal(GuardReason.AppData, Guard.CheckMoveSource(@"D:\Déporté\Google").Reason);
        Assert.Equal(GuardReason.AppData, Guard.CheckMoveSource(@"D:\Déporté").Reason);
    }

    [Theory]
    [InlineData(@"D:\Profils", GuardReason.ContainsProtectedFolder)]
    [InlineData(@"D:\Profils\Paul\Documents\a.txt", GuardReason.OtherUserProfile)]
    [InlineData(@"D:\Profils\Paul\NTUSER.DAT", GuardReason.OtherUserProfile)]
    [InlineData(@"D:\Profils\Paul\AppData\Roaming\x", GuardReason.AppData)]
    [InlineData(@"D:\Profils\Zoé\NTUSER.DAT", GuardReason.ProtectedFile)]
    [InlineData(@"D:\Profils\Zoé\AppData\Local\x", GuardReason.AppData)]
    [InlineData(@"D:\Profils\Zoé", GuardReason.ContainsProtectedFolder)]
    [InlineData(@"C:\Users\Paul\Documents", GuardReason.OtherUserProfile)]
    public void Dossier_Users_deporte_par_junction_reste_protege_a_son_emplacement_reel(string path, GuardReason reason)
    {
        _resolver.Links[@"C:\Users"] = @"D:\Profils";
        var verdict = Guard.CheckMoveSource(path);
        Assert.False(verdict.IsAllowed);
        Assert.False(Guard.CheckMoveDestination(path).IsAllowed);
        if (path != @"D:\Profils")
        {
            Assert.Equal(reason, verdict.Reason);
        }
    }

    [Theory]
    [InlineData(@"C:\Users\Zoé\Documents\thèse")]
    [InlineData(@"D:\Profils\Zoé\Documents\thèse")]
    [InlineData(@"D:\Profils\Public\Vidéos\film.mkv")]
    [InlineData(@"D:\Autre")]
    public void Dossier_Users_deporte_laisse_l_acces_a_ses_propres_documents(string path)
    {
        _resolver.Links[@"C:\Users"] = @"D:\Profils";
        Assert.True(Guard.CheckMoveSource(path).IsAllowed);
        Assert.True(Guard.CheckMoveDestination(path).IsAllowed);
    }

    [Fact]
    public void Profil_seul_deporte_reste_protege_a_son_emplacement_reel()
    {
        _resolver.Links[@"C:\Users\Zoé"] = @"E:\Zoé";
        Assert.False(Guard.CheckMoveSource(@"E:\Zoé").IsAllowed);
        Assert.Equal(GuardReason.ProtectedFile, Guard.CheckMoveSource(@"E:\Zoé\ntuser.dat").Reason);
        Assert.True(Guard.CheckMoveSource(@"E:\Zoé\Documents").IsAllowed);
    }

    [Theory]
    [InlineData(CleanupCategoryId.UserTemp, @"C:\Users\Zoé\AppData\Local\Temp")]
    [InlineData(CleanupCategoryId.WindowsTemp, @"C:\Windows\Temp")]
    public void Dossier_d_extraction_NET_refuse(CleanupCategoryId category, string temp)
    {
        Assert.False(Guard.CheckCleanup(category, temp + @"\.net").IsAllowed);
        Assert.False(Guard.CheckCleanupHandlePath(category, temp + @"\.NET\PCOptimizer\x\a.dll").IsAllowed);
        Assert.True(Guard.CheckCleanupHandlePath(category, temp + @"\.nets\a.dll").IsAllowed);
    }

    [Fact]
    public void Application_elle_meme_protegee()
    {
        Assert.Equal(GuardReason.OwnFiles, Guard.CheckMoveSource(@"C:\Outils").Reason);
        Assert.Equal(GuardReason.OwnFiles, Guard.CheckMoveSource(@"C:\Outils\PCOptimizer.exe").Reason);
        Assert.True(Guard.CheckMoveSource(@"C:\Outils\Autre").IsAllowed);
    }

    [Theory]
    [InlineData(CleanupCategoryId.UserTemp, @"C:\Users\Zoé\AppData\Local\Temp\a.tmp")]
    [InlineData(CleanupCategoryId.WindowsTemp, @"C:\Windows\Temp\x\y.log")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_0001")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Microsoft\Edge\User Data\Profile 2\Code Cache\js\x")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Mozilla\Firefox\Profiles\ab.default-release\cache2\entries\A1")]
    [InlineData(CleanupCategoryId.Thumbnails, @"C:\Users\Zoé\AppData\Local\Microsoft\Windows\Explorer\thumbcache_256.db")]
    [InlineData(CleanupCategoryId.WindowsUpdateCache, @"C:\Windows\SoftwareDistribution\Download\abc")]
    [InlineData(CleanupCategoryId.WindowsOld, @"C:\Windows.old")]
    [InlineData(CleanupCategoryId.WindowsOld, @"C:\Windows.old\Windows\System32\a.dll")]
    public void Cibles_de_nettoyage_acceptees_uniquement_dans_leur_categorie(CleanupCategoryId category, string path)
    {
        Assert.True(Guard.CheckCleanup(category, path).IsAllowed);
        Assert.True(Guard.CheckCleanupHandlePath(category, @"\\?\" + path).IsAllowed);
        foreach (var other in Enum.GetValues<CleanupCategoryId>().Where(c => c != category))
        {
            Assert.False(Guard.CheckCleanup(other, path).IsAllowed);
        }
    }

    [Theory]
    [InlineData(CleanupCategoryId.UserTemp, @"C:\Users\Zoé\AppData\Local\Temp")]
    [InlineData(CleanupCategoryId.UserTemp, @"C:\Users\Zoé\AppData\Local\Tempo\a")]
    [InlineData(CleanupCategoryId.UserTemp, @"C:\Users\Paul\AppData\Local\Temp\a")]
    [InlineData(CleanupCategoryId.WindowsTemp, @"C:\Windows\Temp")]
    [InlineData(CleanupCategoryId.WindowsTemp, @"C:\Windows\System32\a.dll")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\Cache")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\Login Data")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\History")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Google\Chrome\User Data\Default\Cache\Login Data")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Roaming\Mozilla\Firefox\Profiles\ab.default\logins.json")]
    [InlineData(CleanupCategoryId.BrowserCache, @"C:\Users\Zoé\AppData\Local\Mozilla\Firefox\Profiles\ab.default\cookies.sqlite")]
    [InlineData(CleanupCategoryId.Thumbnails, @"C:\Users\Zoé\AppData\Local\Microsoft\Windows\Explorer\autre.db")]
    [InlineData(CleanupCategoryId.Thumbnails, @"C:\Users\Zoé\AppData\Local\Microsoft\Windows\Explorer\thumbcache_1.db\x")]
    [InlineData(CleanupCategoryId.WindowsUpdateCache, @"C:\Windows\SoftwareDistribution\DataStore\DataStore.edb")]
    [InlineData(CleanupCategoryId.WindowsOld, @"C:\Windows")]
    [InlineData(CleanupCategoryId.WindowsOld, @"D:\Windows.old")]
    [InlineData(CleanupCategoryId.WindowsOld, @"C:\Windows.old2\x")]
    public void Hors_cible_refuse(CleanupCategoryId category, string path)
    {
        Assert.False(Guard.CheckCleanup(category, path).IsAllowed);
        Assert.False(Guard.CheckCleanupHandlePath(category, path).IsAllowed);
    }

    [Fact]
    public void Junction_dans_Temp_vers_les_documents_refusee()
    {
        _resolver.Links[@"C:\Users\Zoé\AppData\Local\Temp\piège"] = @"C:\Users\Zoé\Documents";
        Assert.False(Guard.CheckCleanup(CleanupCategoryId.UserTemp, @"C:\Users\Zoé\AppData\Local\Temp\piège\thèse.docx").IsAllowed);
        Assert.False(Guard.CheckCleanupHandlePath(CleanupCategoryId.UserTemp, @"\\?\C:\Users\Zoé\Documents\thèse.docx").IsAllowed);
    }

    [Theory]
    [InlineData(CleanupCategoryId.RecycleBin)]
    [InlineData(CleanupCategoryId.ComponentStore)]
    public void Categories_sans_chemin_ne_ciblent_aucun_fichier(CleanupCategoryId category) =>
        Assert.Empty(CleanupTargets.For(category, FakeLocations.Default));

    [Fact]
    public void Emplacement_systeme_illisible_empeche_la_creation_du_controle()
    {
        var broken = new FakeLocations { Locations = FakeLocations.Default with { WindowsDirectory = "" } };
        Assert.Throws<InvalidOperationException>(() => new PathGuard(broken, _resolver));
    }
}
