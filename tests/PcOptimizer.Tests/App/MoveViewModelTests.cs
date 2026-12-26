using System.IO;
using PcOptimizer.App.Services;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Moving;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

public class MoveViewModelTests
{
    private readonly FakeServices _services = new(FakePcs.SlowAndFull);
    private readonly FakeDialogs _dialogs;
    private readonly MoveDraft _draft = new();

    public MoveViewModelTests() => _dialogs = new FakeDialogs(_services);

    private FakeMoves Moves => _services.Moves;

    [Fact]
    public async Task Le_bouton_principal_attend_la_source_et_la_destination()
    {
        var screen = await ActivatedAsync();
        Assert.False(screen.PrepareCommand.CanExecute(null));
        Choose(screen, KnownFolderId.Videos);
        Assert.False(screen.PrepareCommand.CanExecute(null));
        screen.SelectedTarget = screen.Targets[0];
        Assert.True(screen.PrepareCommand.CanExecute(null));
        Assert.Equal(@"Nouvel emplacement : D:\Videos", screen.DestinationText);
    }

    [Fact]
    public async Task Onedrive_et_disque_refuse_ne_peuvent_pas_etre_choisis()
    {
        var screen = await ActivatedAsync();
        Choose(screen, KnownFolderId.Desktop);
        Assert.Null(screen.SelectedKnownFolder);
        Assert.Null(screen.Source);
        Assert.Contains("OneDrive", screen.KnownFolders[0].Note, StringComparison.Ordinal);

        Choose(screen, KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets.Single(t => !t.CanChoose);
        Assert.Null(screen.SelectedTarget);
        Assert.False(screen.PrepareCommand.CanExecute(null));
    }

    [Fact]
    public async Task Copie_confirmee_les_originaux_attendent_l_utilisateur()
    {
        var screen = await ActivatedAsync();
        Choose(screen, KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets[0];
        await screen.PrepareCommand.ExecuteAsync(null);

        var request = Assert.Single(Moves.Requests);
        Assert.Equal((MoveKind.KnownFolder, KnownFolderId.Videos, @"D:\", false), (request.Kind, request.KnownFolder!.Value, request.DestinationDirectory, request.LeaveLink));
        Assert.Equal(["copier"], Moves.Actions);
        var job = Assert.Single(screen.OpenJobs);
        Assert.True(job.CanFinalize);
        Assert.True(job.CanRollBack);
        Assert.False(job.CanResume);
        Assert.Null(screen.Source);

        var recap = _dialogs.Shown.Single();
        Assert.True(recap.Gauge!.HasAfter);
        Assert.NotNull(recap.InterruptionText);
    }

    [Fact]
    public async Task Renoncer_ou_etre_bloque_ne_copie_rien_et_garde_le_choix()
    {
        var screen = await ActivatedAsync();
        Choose(screen, KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets[0];
        _dialogs.Confirms = false;
        await screen.PrepareCommand.ExecuteAsync(null);
        _dialogs.Confirms = true;
        Moves.Blockers = ["Il manque 12 Go."];
        await screen.PrepareCommand.ExecuteAsync(null);
        Assert.Empty(Moves.Actions);
        Assert.NotNull(screen.Source);
        Assert.NotNull(screen.SelectedTarget);
    }

    [Fact]
    public async Task Un_dossier_choisi_a_la_main_peut_laisser_un_lien()
    {
        _services.PickedFolder = @"C:\Users\Camille\Films de vacances";
        var screen = await ActivatedAsync();
        await screen.PickFolderCommand.ExecuteAsync(null);
        Assert.True(screen.CanLeaveLink);
        screen.SelectedTarget = screen.Targets[0];
        screen.LeaveLink = true;
        await screen.PrepareCommand.ExecuteAsync(null);
        var request = Assert.Single(Moves.Requests);
        Assert.Equal((MoveKind.UserItem, true), (request.Kind, request.LeaveLink));

        // Un fichier ne peut pas être remplacé par un lien.
        _services.PickedFile = @"C:\Users\Camille\archive.zip";
        await screen.PickFileCommand.ExecuteAsync(null);
        Assert.False(screen.CanLeaveLink);
        Assert.False(screen.LeaveLink);
    }

    [Fact]
    public async Task Un_dossier_windows_choisi_a_la_main_reste_un_dossier_windows()
    {
        _services.PickedFolder = @"c:\users\camille\VIDEOS";
        var screen = await ActivatedAsync();
        await screen.PickFolderCommand.ExecuteAsync(null);
        Assert.Equal(KnownFolderId.Videos, screen.Source!.KnownFolder);

        _services.PickedFolder = @"C:\Users\Camille\OneDrive\Bureau";
        await screen.PickFolderCommand.ExecuteAsync(null);
        Assert.Contains("OneDrive", screen.Notice!.Text, StringComparison.Ordinal);
        Assert.Equal(KnownFolderId.Videos, screen.Source.KnownFolder);
    }

    [Fact]
    public async Task Reprend_l_element_choisi_dans_l_espace_disque()
    {
        _draft.Propose(@"C:\Users\Camille\archive.zip", isFolder: false);
        var screen = await ActivatedAsync();
        Assert.Equal(@"C:\Users\Camille\archive.zip", screen.CustomSource);
        Assert.False(screen.CanLeaveLink);
        Assert.NotEmpty(screen.Targets);
        Assert.Empty(Moves.Requests);
    }

    [Fact]
    public async Task Le_dossier_d_accueil_doit_etre_sur_le_disque_choisi()
    {
        var screen = await ActivatedAsync();
        Choose(screen, KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets[0];
        _services.PickedFolder = @"D:\Famille";
        screen.PickDestinationCommand.Execute(null);
        Assert.Equal(@"Nouvel emplacement : D:\Famille\Videos", screen.DestinationText);
        _services.PickedFolder = @"C:\Autre";
        screen.PickDestinationCommand.Execute(null);
        Assert.Equal(@"D:\Famille", screen.DestinationDirectory);
        Assert.Equal(NoticeKind.Warning, screen.Notice!.Kind);
    }

    [Fact]
    public async Task Chaque_deplacement_ouvert_ne_propose_que_ses_actions_possibles()
    {
        Moves.Jobs.AddRange([FakeMoves.Awaiting, FakeMoves.Interrupted, FakeMoves.Deleting, FakeMoves.Damaged]);
        var screen = await ActivatedAsync();
        var rows = screen.OpenJobs.ToDictionary(r => r.Job.Id);
        Assert.Equal((true, false, true), Actions(rows[FakeMoves.Awaiting.Id]));
        Assert.Equal((false, true, true), Actions(rows[FakeMoves.Interrupted.Id]));
        Assert.Equal((false, true, false), Actions(rows[FakeMoves.Deleting.Id]));
        Assert.Equal((false, false, false), Actions(rows[FakeMoves.Damaged.Id]));
        Assert.Equal("Images", rows[FakeMoves.Awaiting.Id].Name);
        Assert.Equal("Musique", rows[FakeMoves.Deleting.Id].Name);
        Assert.False(rows[FakeMoves.Damaged.Id].CanShow);
        Assert.Contains("ne supprimez rien", rows[FakeMoves.Damaged.Id].Explanation, StringComparison.Ordinal);

        static (bool, bool, bool) Actions(MoveJobRow row) => (row.CanFinalize, row.CanResume, row.CanRollBack);
    }

    [Fact]
    public async Task Confirmer_est_definitif_et_montre_la_place_gagnee()
    {
        Moves.Jobs.Add(FakeMoves.Awaiting);
        var screen = await ActivatedAsync();
        await screen.FinalizeCommand.ExecuteAsync(screen.OpenJobs[0]);
        Assert.Equal(["confirmer"], Moves.Actions);
        Assert.Empty(screen.OpenJobs);
        var recap = _dialogs.Shown.Single();
        Assert.Equal(Reversibility.Irreversible, recap.Recap.Reversibility);
        Assert.True(recap.Gauge!.FreeAfterBytes > recap.Gauge.FreeBytes);
        Assert.StartsWith("Supprimer les originaux", recap.ConfirmLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reprendre_une_suppression_rappelle_qu_elle_est_definitive()
    {
        Moves.Jobs.Add(FakeMoves.Deleting);
        var screen = await ActivatedAsync();
        _dialogs.Confirms = false;
        await screen.ResumeCommand.ExecuteAsync(screen.OpenJobs[0]);
        Assert.Empty(Moves.Actions);
        Assert.Equal(Reversibility.Irreversible, _dialogs.Shown.Single().Recap.Reversibility);
        _dialogs.Confirms = true;
        await screen.ResumeCommand.ExecuteAsync(screen.OpenJobs[0]);
        Assert.Equal(["reprendre"], Moves.Actions);
    }

    [Fact]
    public async Task Revenir_en_arriere()
    {
        Moves.Jobs.Add(FakeMoves.Interrupted);
        var screen = await ActivatedAsync();
        await screen.RollBackCommand.ExecuteAsync(screen.OpenJobs[0]);
        Assert.Equal(["revenir"], Moves.Actions);
    }

    [Fact]
    public async Task Un_deplacement_sans_issue_se_retire_de_la_liste()
    {
        Moves.Jobs.AddRange([FakeMoves.Damaged, FakeMoves.Awaiting]);
        var screen = await ActivatedAsync();
        await screen.CloseCommand.ExecuteAsync(screen.OpenJobs.Single(j => j.Job.Id == FakeMoves.Awaiting.Id));
        Assert.Empty(_dialogs.Shown);
        await screen.CloseCommand.ExecuteAsync(screen.OpenJobs.Single(j => j.CanClose));
        Assert.Equal(["retirer"], Moves.Actions);
        Assert.Single(screen.OpenJobs);
    }

    [Fact]
    public async Task Liste_illisible_et_simulation_en_erreur_sont_expliquees()
    {
        Moves.JobsError = new IOException("refus");
        Moves.SimulateError = new IOException("refus");
        var screen = await ActivatedAsync();
        Assert.Equal(NoticeKind.Warning, screen.JobsAlert!.Kind);
        Choose(screen, KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets[0];
        await screen.PrepareCommand.ExecuteAsync(null);
        Assert.Contains("Rien n'a été copié", screen.Notice!.Text, StringComparison.Ordinal);
        Assert.Empty(_dialogs.Shown);
    }

    [Fact]
    public async Task Aucun_autre_disque_est_un_etat_explique()
    {
        Moves.Targets = [];
        var screen = await ActivatedAsync();
        Choose(screen, KnownFolderId.Videos);
        Assert.Contains("Aucun autre disque", screen.TargetsMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Les_jeux_du_disque_de_windows_sont_guides()
    {
        var screen = await ActivatedAsync();
        Assert.Equal(2, screen.Games.Count);
        Assert.DoesNotContain(screen.Games.SelectMany(g => g.Games), g => g.Name == "Portal 2");
        Assert.All(screen.Games, g => Assert.NotEmpty(g.Steps));
        Assert.Equal("Inconnu", screen.Games.SelectMany(g => g.Games).Single(g => g.Name == "Rocket League").Size);
    }

    private static void Choose(MoveViewModel screen, KnownFolderId id) =>
        screen.SelectedKnownFolder = screen.KnownFolders.Single(f => f.Folder.Id == id);

    private async Task<MoveViewModel> ActivatedAsync()
    {
        var screen = new MoveViewModel(Moves, Moves, _services, _dialogs, _services, _services, new OperationHost(_services), _draft, _services);
        await screen.ActivateAsync();
        return screen;
    }
}
