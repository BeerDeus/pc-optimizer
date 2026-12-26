using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Windows.Elevation;

namespace PcOptimizer.Tests.Windows.Elevation;

/// <summary>Client et travailleur réels sur un vrai tube, dans ce même processus et sans élévation.</summary>
public class ElevatedClientTests
{
    private static readonly ElevatedRequest[] Batch =
        [new CleanSystemCategoryRequest(CleanupCategoryId.WindowsTemp), new SetHibernationRequest(true)];

    [Fact]
    public async Task Un_lot_traverse_le_tube_reel()
    {
        Task<ElevatedWorker.ExitCode>? worker = null;
        var handler = new RecordingHandler();
        var client = new ElevatedClient(
            name =>
            {
                worker = Task.Run(() => ElevatedWorker.ServeAsync(name, () => [handler]));
                return Process.GetCurrentProcess();
            },
            null);
        var responses = await client.SendAsync(Batch, null, default).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.All(responses, r => Assert.Equal(ElevatedStatus.Succeeded, r.Status));
        Assert.Equal(Batch, handler.Received);
        Assert.Equal(ElevatedWorker.ExitCode.Completed, await worker!.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task Refuser_la_fenetre_UAC_refuse_tout_le_lot()
    {
        var responses = await new ElevatedClient(_ => throw new Win32Exception(1223), null).SendAsync(Batch, null, default);
        Assert.Equal([ElevatedStatus.Declined, ElevatedStatus.Declined], responses.Select(r => r.Status));
    }

    [Fact]
    public async Task Un_probleme_autour_du_programme_empeche_de_demander_les_droits()
    {
        var client = new ElevatedClient(_ => throw new InvalidOperationException("Ne doit jamais être lancé."), null, () => "DLL suspecte");
        var responses = await client.SendAsync(Batch, null, default);
        Assert.All(responses, r => Assert.Equal((ElevatedStatus.Failed, "DLL suspecte"), (r.Status, r.Message)));
    }

    [Fact]
    public async Task Un_lancement_impossible_est_explique()
    {
        var responses = await new ElevatedClient(_ => throw new Win32Exception(2), null).SendAsync(Batch, null, default);
        Assert.All(responses, r => Assert.Equal(ElevatedStatus.Failed, r.Status));
    }

    [Fact]
    public async Task Un_travailleur_ferme_aussitot_n_est_pas_attendu_trente_secondes()
    {
        var watch = Stopwatch.StartNew();
        var responses = await new ElevatedClient(_ => Command("/c exit 1"), null).SendAsync(Batch, null, default);
        Assert.All(responses, r => Assert.Equal(ElevatedStatus.Failed, r.Status));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), "Attente trop longue : " + watch.Elapsed);
    }

    [Fact]
    public async Task Un_autre_processus_au_bout_du_tube_est_refuse()
    {
        var handler = new RecordingHandler();
        using var other = Command("/k");
        try
        {
            // Le travailleur annoncé est « cmd », mais c'est ce processus de test qui se connecte.
            var client = new ElevatedClient(
                name =>
                {
                    _ = Task.Run(() => ElevatedWorker.ServeAsync(name, () => [handler]));
                    return Process.GetProcessById(other.Id);
                },
                null);
            var responses = await client.SendAsync(Batch, null, default).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.All(responses, r => Assert.Contains("autre programme", r.Message, StringComparison.Ordinal));
            Assert.Empty(handler.Received);
        }
        finally
        {
            other.Kill();
        }
    }

    [Fact]
    public void Seul_ce_programme_est_reconnu_comme_parent()
    {
        using var other = Command("/k");
        try
        {
            using var own = ProgramIdentity.OpenIfSameProgram(Environment.ProcessId);
            Assert.False(own!.IsInvalid);
            Assert.Null(ProgramIdentity.OpenIfSameProgram(other.Id));
        }
        finally
        {
            other.Kill();
        }
    }

    [Fact]
    public async Task Un_nom_de_tube_deja_pris_est_refuse()
    {
        var name = ElevationPipe.CreateName();
        Assert.True(ElevationPipe.IsValidName(name));
        await using var first = ElevationPipe.CreateServer(name);
        var error = Record.Exception(() => ElevationPipe.CreateServer(name).Dispose());
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
    }

    [Fact]
    public async Task Sans_application_au_bout_du_tube_le_travailleur_abandonne() =>
        Assert.Equal(
            ElevatedWorker.ExitCode.Unreachable,
            await ElevatedWorker.ServeAsync(ElevationPipe.CreateName(), () => [], TimeSpan.FromMilliseconds(300)));

    [Fact]
    public void Des_arguments_inattendus_arretent_le_travailleur_avant_toute_action()
    {
        // Jamais de nom valide ici : la suite durcirait le processus de test lui-même.
        string[][] invalid =
        [
            [], ["--autre"], [ElevatedWorker.Argument], [ElevatedWorker.Argument, "nom"],
            [ElevatedWorker.Argument, ElevationPipe.CreateName(), @"C:\Windows"],
            [ElevatedWorker.Argument, @"..\" + ElevationPipe.CreateName()],
            [ElevatedWorker.Argument, "PCOptimizer-" + new string('G', 32)],
        ];
        Assert.All(invalid, args => Assert.Equal((int)ElevatedWorker.ExitCode.InvalidArguments, ElevatedWorker.Run(args)));
        Assert.True(ElevatedWorker.IsWorkerInvocation([ElevatedWorker.Argument, "x"]));
        Assert.False(ElevatedWorker.IsWorkerInvocation(["fichier.txt"]));
    }

    [Fact]
    public void Chaque_demande_systeme_a_un_seul_gestionnaire()
    {
        // Construction et questions seulement : aucune demande n'est exécutée.
        var handlers = ElevatedWorker.CreateSystemHandlers();
        ElevatedRequest[] own =
        [
            new CreateRestorePointRequest(), new AnalyzeSystemCleanupRequest(), new SetHibernationRequest(true),
            .. ElevatedCategories.Allowed.Select(c => new CleanSystemCategoryRequest(c)),
        ];
        Assert.All(own, r => Assert.Single(handlers, h => h.CanHandle(r)));
        ElevatedRequest[] others = [new SetMachineStartupEntryRequest("x", true), new ReadDeepDiagnosticsRequest()];
        Assert.All(others, r => Assert.DoesNotContain(handlers, h => h.CanHandle(r)));
    }

    private static Process Command(string arguments) => Process.Start(new ProcessStartInfo("cmd.exe", arguments)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
    })!;

    private sealed class RecordingHandler : IElevatedRequestHandler
    {
        public List<ElevatedRequest> Received { get; } = [];

        public bool CanHandle(ElevatedRequest request) => true;

        public Task<ElevatedResponse> HandleAsync(
            ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Received.Add(request);
            return Task.FromResult(new ElevatedResponse { Status = ElevatedStatus.Succeeded });
        }
    }
}
