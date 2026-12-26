using System.IO;
using Microsoft.Win32;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.Tests.Windows.Startup;

public class WindowsStartupTests
{
    private const string PackagedApps =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    private const string Packages =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static string SystemFile(string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);

    private static string TaskXml(string triggers, string command = @"C:\Absent\tâche.exe") =>
        $"<Task><Triggers>{triggers}</Triggers><Actions><Exec><Command>{command}</Command><Arguments>/x</Arguments></Exec></Actions></Task>";

    [Fact]
    public async Task Cles_vides_ou_absentes_donnent_une_liste_vide_sans_rien_creer()
    {
        using var pc = new StartupSandbox();
        var snapshot = await pc.Inventory.ReadAsync(CancellationToken.None);
        Assert.Empty(snapshot.Entries);
        Assert.Empty(snapshot.Issues);
        Assert.Equal("(absente)", pc.Dump(pc.Locations.User, StartupSandbox.Approved));
    }

    [Fact]
    public async Task Programme_du_registre_lu_avec_son_editeur()
    {
        using var pc = new StartupSandbox();
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Qui suis-je", @"""%SystemRoot%\System32\whoami.exe"" /x", RegistryValueKind.ExpandString);
        var entry = await pc.Single("RegistryUser|Qui suis-je");
        Assert.Equal(SystemFile("whoami.exe"), entry.ExecutablePath, ignoreCase: true);
        Assert.Equal(@"""%SystemRoot%\System32\whoami.exe"" /x", entry.Command);
        Assert.False(string.IsNullOrWhiteSpace(entry.Name));
        Assert.False(entry.TargetMissing);
        Assert.True(entry.IsEnabled);
        Assert.False(entry.RequiresElevation);
        Assert.Null(entry.ProtectedReason);
        Assert.False(string.IsNullOrWhiteSpace(entry.Publisher));
    }

    [Fact]
    public async Task Valeurs_que_Windows_ne_lance_pas_ignorees()
    {
        using var pc = new StartupSandbox();
        pc.Set(pc.Locations.User, StartupSandbox.Run, "", "par-defaut.exe", RegistryValueKind.String);
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Nombre", 1, RegistryValueKind.DWord);
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Vide", " ", RegistryValueKind.String);
        Assert.Empty(await pc.Inventory.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Cible_manquante_signalee_mais_jamais_pour_le_reseau()
    {
        using var pc = new StartupSandbox();
        var missing = pc.Files.Combine("été absent", "appli.exe");
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Absente", $"\"{missing}\" /x", RegistryValueKind.String);
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Réseau", @"\\serveur-inexistant.invalid\partage\appli.exe", RegistryValueKind.String);
        var absent = await pc.Single("RegistryUser|Absente");
        Assert.True(absent.TargetMissing);
        Assert.Equal(missing, absent.ExecutablePath);
        Assert.Equal("Absente", absent.Name);
        Assert.Null(absent.Publisher);
        Assert.Null((await pc.Single("RegistryUser|Réseau")).TargetMissing);
    }

    [Theory]
    [InlineData(StartupSource.RegistryUser, StartupSandbox.Run, "Run")]
    [InlineData(StartupSource.RegistryMachine, StartupSandbox.Run, "Run")]
    [InlineData(StartupSource.RegistryMachine32, StartupSandbox.Run32, "Run32")]
    public async Task Desactiver_puis_reactiver_laisse_la_cle_Run_intacte(StartupSource source, string run, string approved)
    {
        using var pc = new StartupSandbox();
        var root = source == StartupSource.RegistryUser ? pc.Locations.User : pc.Locations.Machine;
        const string Name = "Éditeur | appli";
        pc.Set(root, run, Name, @"%ProgramFiles%\Été\appli.exe  /x ", RegistryValueKind.ExpandString);
        pc.Set(root, run, "Autre", @"C:\Autre\autre.exe", RegistryValueKind.String);
        var before = pc.Dump(root, run);
        var id = $"{source}|{Name}";
        var approvedPath = $@"{StartupSandbox.Approved}\{approved}";

        // État absent = activé, et ne rien demander de nouveau n'écrit rien.
        var entry = await pc.Single(id);
        Assert.True(entry.IsEnabled);
        Assert.Equal(source != StartupSource.RegistryUser, entry.RequiresElevation);
        pc.Writer.SetEnabled(entry, true);
        Assert.Equal("(absente)", pc.Dump(root, approvedPath));

        pc.Writer.SetEnabled(entry, false);
        Assert.False((await pc.Single(id)).IsEnabled);
        var value = Assert.IsType<byte[]>(pc.Get(root, approvedPath, Name));
        Assert.Equal(12, value.Length);
        Assert.Equal(3, value[0]);
        Assert.InRange(
            DateTime.FromFileTimeUtc(BitConverter.ToInt64(value, 4)), DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));

        pc.Writer.SetEnabled(entry, true);
        Assert.True((await pc.Single(id)).IsEnabled);
        Assert.Equal(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, pc.Get(root, approvedPath, Name));

        Assert.Equal(before, pc.Dump(root, run));
        Assert.Null(pc.Get(root, approvedPath, "Autre"));
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0 }, true)]
    [InlineData(new byte[0], true)]
    [InlineData(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, false)]
    [InlineData(new byte[] { 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    public void Etat_lu_sur_le_bit_de_poids_faible(byte[] value, bool enabled)
    {
        Assert.Equal(enabled, StartupApprovedValue.Decode(value).IsEnabled);
    }

    [Fact]
    public void Ancienne_valeur_preservee_hors_etat_et_date()
    {
        var date = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        byte[] previous = [6, 9, 8, 7, 1, 1, 1, 1, 1, 1, 1, 1, 42];
        var disabled = StartupApprovedValue.Encode(false, date, previous);
        Assert.Equal(new byte[] { 7, 9, 8, 7 }, disabled[..4]);
        Assert.Equal(date.ToFileTimeUtc(), BitConverter.ToInt64(disabled, 4));
        Assert.Equal(new byte[] { 42 }, disabled[12..]);
        Assert.Equal(new byte[] { 6, 9, 8, 7, 0, 0, 0, 0, 0, 0, 0, 0, 42 }, StartupApprovedValue.Encode(true, date, disabled));
        Assert.Equal(6, previous[0]);
    }

    [Fact]
    public async Task Raccourci_avec_accents_lu_desactive_et_intact()
    {
        using var pc = new StartupSandbox();
        var target = pc.Files.File(@"Mon éditeur\Été à la plage.exe");
        var link = Path.Combine(pc.Locations.UserFolder!, "Démarrage d'été.lnk");
        await StartupSandbox.CreateShortcut(link, target, "/réduit \"a b\"");
        File.WriteAllText(Path.Combine(pc.Locations.UserFolder!, "desktop.ini"), "[x]");
        var before = File.ReadAllBytes(link);

        var entry = Assert.Single(await pc.Inventory.ListAsync(CancellationToken.None));
        Assert.Equal("FolderUser|Démarrage d'été.lnk", entry.Id);
        Assert.Equal("Démarrage d'été", entry.Name);
        Assert.Equal(target, entry.ExecutablePath, ignoreCase: true);
        Assert.Equal($"\"{target}\" /réduit \"a b\"", entry.Command, ignoreCase: true);
        Assert.False(entry.TargetMissing);

        pc.Writer.SetEnabled(entry, false);
        Assert.False((await pc.Single(entry.Id)).IsEnabled);
        Assert.NotNull(pc.Get(pc.Locations.User, StartupSandbox.Approved + @"\StartupFolder", "Démarrage d'été.lnk"));
        pc.Writer.SetEnabled(entry, true);
        Assert.True((await pc.Single(entry.Id)).IsEnabled);
        Assert.Equal(before, File.ReadAllBytes(link));
    }

    [Fact]
    public async Task Raccourci_casse_ou_endommage_ne_cache_pas_les_autres()
    {
        using var pc = new StartupSandbox();
        var target = pc.Files.File("cible.exe");
        await StartupSandbox.CreateShortcut(Path.Combine(pc.Locations.MachineFolder!, "cassé.lnk"), target, null);
        File.Delete(target);
        File.WriteAllText(Path.Combine(pc.Locations.MachineFolder!, "endommagé.lnk"), "pas un raccourci");
        File.WriteAllText(Path.Combine(pc.Locations.MachineFolder!, "script.cmd"), "rem");

        var snapshot = await pc.Inventory.ReadAsync(CancellationToken.None);
        Assert.Equal(3, snapshot.Entries.Count);
        Assert.All(snapshot.Entries, e => Assert.True(e.RequiresElevation));
        Assert.True(snapshot.Entries.Single(e => e.Name == "cassé").TargetMissing);
        Assert.Null(snapshot.Entries.Single(e => e.Name == "endommagé").TargetMissing);
        Assert.False(snapshot.Entries.Single(e => e.Name == "script").TargetMissing);
        Assert.All(snapshot.Issues, i => Assert.Equal("endommagé.lnk", i.Item));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    [InlineData(4, true, true)]
    public async Task Application_du_Store_selon_son_etat(int state, bool enabled, bool isProtected)
    {
        using var pc = new StartupSandbox();
        const string Task = PackagedApps + @"\Editeur.MonApp_abc\Lancement";
        pc.Set(pc.Locations.User, Task, "State", state, RegistryValueKind.DWord);
        pc.Set(pc.Locations.User, Task, "LastDisabledTime", 5, RegistryValueKind.DWord);
        pc.Set(pc.Locations.User, PackagedApps + @"\Editeur.MonApp_abc\Schemas", "Autre", 1, RegistryValueKind.DWord);
        pc.Set(pc.Locations.User, Packages + @"\Editeur.MonApp_1.0.0.0_x64__abc", "DisplayName", "Mon appli à moi", RegistryValueKind.String);

        var entry = await pc.Single(@"PackagedApp|Editeur.MonApp_abc\Lancement");
        Assert.Equal("Mon appli à moi", entry.Name);
        Assert.Equal(enabled, entry.IsEnabled);
        Assert.Equal(isProtected, entry.ProtectedReason is not null);
        Assert.False(entry.RequiresElevation);
        if (isProtected)
        {
            Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry, !enabled));
            Assert.Equal(state, pc.Get(pc.Locations.User, Task, "State"));
            return;
        }

        pc.Writer.SetEnabled(entry, true);
        Assert.Equal(2, pc.Get(pc.Locations.User, Task, "State"));
        pc.Writer.SetEnabled(entry, false);
        Assert.Equal(1, pc.Get(pc.Locations.User, Task, "State"));
        Assert.Equal(5, pc.Get(pc.Locations.User, Task, "LastDisabledTime"));
    }

    [Fact]
    public async Task Nom_de_secours_si_la_ressource_du_paquet_est_illisible()
    {
        using var pc = new StartupSandbox();
        pc.Set(pc.Locations.User, PackagedApps + @"\Editeur.MonApp_abc\A", "State", 2, RegistryValueKind.DWord);
        pc.Set(pc.Locations.User, PackagedApps + @"\Editeur.MonApp_abc\B", "State", 1, RegistryValueKind.DWord);
        pc.Set(
            pc.Locations.User, Packages + @"\Editeur.MonApp_1.0.0.0_x64__abc", "DisplayName",
            "@{Editeur.MonApp_1.0.0.0_x64__abc?ms-resource://Editeur.MonApp/Resources/Nom}", RegistryValueKind.String);
        var names = (await pc.Inventory.ListAsync(CancellationToken.None)).Select(e => e.Name).Order();
        Assert.Equal(["MonApp (A)", "MonApp (B)"], names);
    }

    [Fact]
    public async Task Taches_a_l_ouverture_de_session_seulement()
    {
        using var pc = new StartupSandbox();
        pc.Tasks.Items.Add(new ScheduledTask(@"\Éditeur\Lancement", TaskXml("<LogonTrigger />"), true));
        pc.Tasks.Items.Add(new ScheduledTask(@"\Mise à jour", TaskXml("<LogonTrigger /><CalendarTrigger />"), true));
        pc.Tasks.Items.Add(new ScheduledTask(@"\Quotidienne", TaskXml("<CalendarTrigger />"), true));
        pc.Tasks.Items.Add(new ScheduledTask(@"\Microsoft\Windows\X", TaskXml("<LogonTrigger />"), true));
        pc.Tasks.Items.Add(new ScheduledTask(@"\Illisible", "?", true));

        var snapshot = await pc.Inventory.ReadAsync(CancellationToken.None);
        Assert.Equal([@"ScheduledTask|\Mise à jour", @"ScheduledTask|\Éditeur\Lancement"],
            snapshot.Entries.Select(e => e.Id).Order(StringComparer.Ordinal));
        Assert.Equal(@"\Illisible", Assert.Single(snapshot.Issues).Item);

        var launch = await pc.Single(@"ScheduledTask|\Éditeur\Lancement");
        Assert.Equal("Lancement", launch.Name);
        Assert.Equal(@"C:\Absent\tâche.exe /x", launch.Command);
        Assert.True(launch.RequiresElevation);
        pc.Writer.SetEnabled(launch, false);
        Assert.False((await pc.Single(launch.Id)).IsEnabled);

        var update = await pc.Single(@"ScheduledTask|\Mise à jour");
        Assert.NotNull(update.ProtectedReason);
        Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(update, false));
    }

    [Fact]
    public void Tache_de_Windows_refusee_avant_tout_appel()
    {
        Assert.Throws<InvalidOperationException>(() => new WindowsScheduledTasks().SetEnabled(@"\microsoft\Windows\X", false));
    }

    [Fact]
    public async Task Source_en_erreur_isolee_et_signalee()
    {
        using var pc = new StartupSandbox();
        pc.Tasks.Error = new UnauthorizedAccessException("refus");
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Appli", @"C:\Absent\appli.exe", RegistryValueKind.String);
        var snapshot = await pc.Inventory.ReadAsync(CancellationToken.None);
        Assert.Single(snapshot.Entries);
        Assert.Equal("refus", Assert.Single(snapshot.Issues).Reason);
    }

    [Fact]
    public async Task Ecriture_refusee_si_l_entree_a_disparu_ou_est_protegee()
    {
        using var pc = new StartupSandbox();
        const string Approved = StartupSandbox.Approved + @"\Run";
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Appli", @"C:\Absent\appli.exe", RegistryValueKind.String);
        var entry = await pc.Single("RegistryUser|Appli");

        // Protégée depuis la lecture : c'est l'état relu qui compte.
        pc.Protection = _ => "Antivirus.";
        Assert.Contains("Antivirus.", Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry, false)).Message);
        pc.Protection = _ => null;

        Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry with { ProtectedReason = "x" }, false));
        Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry with { Id = "RegistryUser|Inconnue" }, false));
        Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry with { Id = "n'importe quoi" }, false));
        Assert.Throws<InvalidOperationException>(
            () => pc.Writer.SetEnabled(entry with { Source = StartupSource.RegistryMachine }, false));

        using (var run = pc.Locations.User.OpenWrite(StartupSandbox.Run)!)
        {
            run.DeleteValue("Appli");
        }

        Assert.Throws<InvalidOperationException>(() => pc.Writer.SetEnabled(entry, false));
        Assert.Equal("(absente)", pc.Dump(pc.Locations.User, Approved));
    }

    [Fact]
    public async Task Inventaire_machine_sans_les_entrees_de_l_utilisateur()
    {
        using var pc = new StartupSandbox();
        pc.Set(pc.Locations.User, StartupSandbox.Run, "Perso", @"C:\Absent\a.exe", RegistryValueKind.String);
        pc.Set(pc.Locations.Machine, StartupSandbox.Run, "Commun", @"C:\Absent\b.exe", RegistryValueKind.String);
        var personal = await pc.Single("RegistryUser|Perso");
        var machine = new WindowsStartupInventory(_ => null, pc.Locations, pc.Tasks, WindowsStartupInventory.MachineSources);
        Assert.Equal("RegistryMachine|Commun", Assert.Single(await machine.ListAsync(CancellationToken.None)).Id);
        Assert.Throws<InvalidOperationException>(() => new WindowsStartupWriter(machine).SetEnabled(personal, false));
        Assert.True((await pc.Single(personal.Id)).IsEnabled);
    }

    [Fact]
    public async Task Annulation_respectee()
    {
        using var pc = new StartupSandbox();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pc.Inventory.ListAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Fichier_local_vu_a_travers_une_junction_mais_lien_casse_absent()
    {
        using var temp = new TempFolder();
        temp.File(@"cible\x.exe");
        var link = temp.Junction("lien", temp.Combine("cible"));
        Assert.True(LocalFile.Inspect(Path.Combine(link, "x.exe")).IsFile);
        Assert.False(LocalFile.Inspect(Path.Combine(link, "y.exe")).IsFile);
        Assert.False(LocalFile.Inspect(temp.Combine("cible")).IsFile);
        Assert.Null(LocalFile.Inspect(@"\\serveur\partage\x.exe").Exists);
        Assert.Null(LocalFile.Inspect(@"relatif\x.exe").Exists);
    }

    [Fact]
    public async Task Inventaire_reel_lisible()
    {
        // Lecture seule du vrai PC : aucune écriture.
        var snapshot = await new WindowsStartupInventory(_ => null).ReadAsync(CancellationToken.None);
        Assert.Equal(snapshot.Entries.Count, snapshot.Entries.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(snapshot.Entries, e => Assert.False(string.IsNullOrWhiteSpace(e.Name)));
        Assert.DoesNotContain(snapshot.Issues, i => i.Item == "Tâches planifiées");
    }

    [Fact]
    public async Task Taches_reelles_lisibles_hors_Windows()
    {
        // Lecture seule : vérifie surtout l'ordre des méthodes COM, qu'aucun test factice ne couvre.
        var issues = new List<PcOptimizer.Core.Actions.ActionIssue>();
        var tasks = await StaThread.Run(() => new WindowsScheduledTasks().List(issues, CancellationToken.None));
        Assert.True(tasks.Count > 0 || issues.Count == 0, string.Join('\n', issues));
        Assert.All(tasks, t =>
        {
            Assert.StartsWith(@"\", t.Path, StringComparison.Ordinal);
            Assert.NotNull(PcOptimizer.Core.Startup.Parsing.ScheduledTaskDefinition.Parse(t.Xml));
        });
        Assert.DoesNotContain(tasks, t => WindowsScheduledTasks.IsWindowsTask(t.Path));
    }
}
