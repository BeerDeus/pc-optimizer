using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Tests.Core.Elevation;

/// <summary>Sessions réelles sur un tube local, sans aucun droit particulier ni autre processus.</summary>
public class ElevatedSessionTests
{
    private static readonly ElevatedClientLimits ShortLimits = new()
    {
        Silence = TimeSpan.FromSeconds(20), CancellationGrace = TimeSpan.FromMilliseconds(300),
    };

    private static readonly CleanSystemCategoryRequest CleanTemp = new(CleanupCategoryId.WindowsTemp);

    [Fact]
    public async Task Un_lot_est_execute_dans_l_ordre_avec_ses_reponses()
    {
        var handler = new FakeHandler((request, progress, _) =>
        {
            progress?.Report(new(0.5, "Moitié", @"C:\Windows\Temp\été"));
            return Task.FromResult<ElevatedResponse>(request is SetHibernationRequest
                ? new() { Status = ElevatedStatus.Succeeded, IsVerified = true }
                : new()
                {
                    Status = ElevatedStatus.Partial,
                    FreedBytes = 5_000_000_000,
                    ProcessedCount = 3,
                    Issues = [new("a", "b")],
                    CategorySizes = new Dictionary<CleanupCategoryId, long?> { [CleanupCategoryId.WindowsOld] = null, [CleanupCategoryId.WindowsTemp] = 4 },
                    DeepDiagnostics = new() { DiskHealthByNumber = new Dictionary<int, PcOptimizer.Core.Diagnostics.DiskHealth> { [1] = new() { WearPercent = 3 } } },
                });
        });
        var steps = new List<OperationProgress>();
        var (responses, worker) = await RunAsync([CleanTemp with { AcknowledgedPersonalFiles = 2 }, new SetHibernationRequest(true)], [handler], new Recorder(steps));
        Assert.Equal(WorkerSessionResult.Completed, worker);
        Assert.Equal([CleanTemp with { AcknowledgedPersonalFiles = 2 }, new SetHibernationRequest(true)], handler.Received);
        Assert.Equal((ElevatedStatus.Partial, 5_000_000_000L, 3), (responses[0].Status, responses[0].FreedBytes, responses[0].ProcessedCount));
        Assert.Equal(new ActionIssue("a", "b"), Assert.Single(responses[0].Issues));
        Assert.Null(responses[0].CategorySizes![CleanupCategoryId.WindowsOld]);
        Assert.Equal(4, responses[0].CategorySizes![CleanupCategoryId.WindowsTemp]);
        Assert.Equal(3, responses[0].DeepDiagnostics!.DiskHealthByNumber[1].WearPercent);
        Assert.True(responses[1].IsVerified);
        Assert.Equal([0.25, 0.75], steps.Select(s => s.Fraction));
    }

    /// <summary>Cas réel vu sur le .exe publié : un avancement sans pourcentage ni détail coupait la session.</summary>
    [Fact]
    public async Task Un_avancement_sans_mesure_et_une_reponse_presque_vide_passent()
    {
        var handler = new FakeHandler((_, progress, _) =>
        {
            progress?.Report(new(null, "Lecture détaillée des disques"));
            return Task.FromResult<ElevatedResponse>(new() { Status = ElevatedStatus.Succeeded, DeepDiagnostics = new() });
        });
        var steps = new List<OperationProgress>();
        var (responses, worker) = await RunAsync([new ReadDeepDiagnosticsRequest()], [handler], new Recorder(steps));
        Assert.Equal(WorkerSessionResult.Completed, worker);
        Assert.Equal(ElevatedStatus.Succeeded, Assert.Single(responses).Status);
        Assert.NotNull(responses[0].DeepDiagnostics);
        Assert.Equal(new OperationProgress(null, "Lecture détaillée des disques"), Assert.Single(steps));
    }

    [Fact]
    public async Task Le_lot_s_arrete_si_le_point_de_restauration_echoue()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult<ElevatedResponse>(new() { Status = ElevatedStatus.Failed, Message = "Désactivé" }));
        var (responses, _) = await RunAsync([new CreateRestorePointRequest(), CleanTemp, CleanTemp], [handler]);
        Assert.Single(handler.Received);
        Assert.Equal("Désactivé", responses[0].Message);
        Assert.All(responses.Skip(1), r => Assert.Contains("Non exécuté", r.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Un_echec_ordinaire_ou_une_exception_n_arrete_pas_le_lot()
    {
        var count = 0;
        var handler = new FakeHandler((_, _, _) => count++ == 0
            ? throw new InvalidOperationException("panne fictive")
            : Task.FromResult<ElevatedResponse>(new() { Status = ElevatedStatus.Succeeded }));
        var (responses, _) = await RunAsync([CleanTemp, CleanTemp], [handler]);
        Assert.Equal([ElevatedStatus.Failed, ElevatedStatus.Succeeded], responses.Select(r => r.Status));
        Assert.Equal("panne fictive", Assert.Single(responses[0].Issues).Reason);
    }

    [Fact]
    public async Task Une_demande_sans_gestionnaire_echoue_proprement()
    {
        var (responses, _) = await RunAsync([new ReadDeepDiagnosticsRequest()], []);
        Assert.Equal(ElevatedStatus.Failed, Assert.Single(responses).Status);
    }

    [Fact]
    public async Task L_annulation_atteint_le_gestionnaire_et_les_demandes_suivantes()
    {
        using var cancel = new CancellationTokenSource();
        var handler = new FakeHandler(async (_, _, token) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        var (responses, worker) = await RunAsync(
            [CleanTemp, CleanTemp], [handler], limits: new() { CancellationGrace = TimeSpan.FromSeconds(30) }, cancellationToken: cancel.Token);
        Assert.Single(handler.Received);
        Assert.All(responses, r => Assert.Equal(ElevatedStatus.Cancelled, r.Status));
        Assert.Equal(WorkerSessionResult.Completed, worker);
    }

    [Fact]
    public async Task Un_lot_deja_annule_n_est_pas_envoye()
    {
        var responses = await ElevatedClientSession.RunAsync(Stream.Null, [CleanTemp], null, null, new CancellationToken(true));
        Assert.Equal(ElevatedStatus.Cancelled, Assert.Single(responses).Status);
    }

    [Fact]
    public async Task Un_travailleur_qui_meurt_donne_une_phrase_honnete()
    {
        await using var pipe = await Pipe.CreateAsync();
        var client = ElevatedClientSession.RunAsync(pipe.Application, [CleanTemp, CleanTemp, CleanTemp], null, ShortLimits, default);
        await pipe.Worker.WriteAsync(ElevatedProtocol.Encode<WorkerMessage>(new HelloMessage(ElevatedProtocol.Version), 1000));
        await pipe.Worker.WriteAsync(ElevatedProtocol.Encode<WorkerMessage>(new StartedMessage(0), 1000));
        await pipe.Worker.WriteAsync(ElevatedProtocol.Encode<WorkerMessage>(
            new ResponseMessage(0, new() { Status = ElevatedStatus.Succeeded }), 1000));
        await pipe.Worker.WriteAsync(ElevatedProtocol.Encode<WorkerMessage>(new StartedMessage(1), 1000));
        await pipe.Worker.DisposeAsync();
        var responses = await client.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal([ElevatedStatus.Succeeded, ElevatedStatus.Failed, ElevatedStatus.Failed], responses.Select(r => r.Status));
        Assert.Contains("on ne sait pas si", responses[1].Message, StringComparison.Ordinal);
        Assert.Contains("avant de commencer", responses[2].Message, StringComparison.Ordinal);
    }

    /// <summary>Tampon nul : sous Windows, l'envoi lui-même reste alors bloqué tant que personne ne lit.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public async Task Un_travailleur_muet_n_est_pas_attendu_indefiniment(int buffer)
    {
        await using var pipe = await Pipe.CreateAsync(buffer);
        var responses = await ElevatedClientSession
            .RunAsync(pipe.Application, [CleanTemp], null, new() { Silence = TimeSpan.FromMilliseconds(200) }, default)
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ElevatedStatus.Failed, Assert.Single(responses).Status);
    }

    [Fact]
    public async Task Un_travailleur_qui_ignore_l_annulation_n_est_pas_attendu_indefiniment()
    {
        await using var pipe = await Pipe.CreateAsync();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var responses = await ElevatedClientSession
            .RunAsync(pipe.Application, [CleanTemp], null, ShortLimits, cancel.Token)
            .WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(ElevatedStatus.Cancelled, Assert.Single(responses).Status);
    }

    [Fact]
    public async Task La_disparition_de_l_application_arrete_le_travail()
    {
        await using var pipe = await Pipe.CreateAsync();
        var started = new TaskCompletionSource();
        var handler = new FakeHandler(async (_, _, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        var worker = ElevatedWorkerSession.RunAsync(pipe.Worker, [handler], default);
        await pipe.Application.WriteAsync(ElevatedProtocol.Encode<ClientMessage>(new BatchMessage(ElevatedProtocol.Version, [CleanTemp, CleanTemp]), 10_000));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await pipe.Application.DisposeAsync();
        Assert.Equal(WorkerSessionResult.ParentGone, await worker.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Single(handler.Received);
    }

    [Theory]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"WindowsTemp","Path":"C:\\Windows\\System32"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"C:\\Windows\\System32"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"UserTemp"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"BrowserCache"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":1}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"WindowsTemp, WindowsOld"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"windowstemp"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":" WindowsTemp"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"7"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"WindowsTemp","Category":"UserTemp"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"clean","Category":"WindowsOld","AcknowledgedPersonalFiles":-1}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"delete","Path":"C:\\"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"Category":"WindowsTemp"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"startup","EntryId":"","Enabled":true}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"startup","EntryId":"a\u0000b","Enabled":true}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"restorePoint"},null]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":null}""")]
    [InlineData("""{"type":"batch","Version":2,"Requests":[{"op":"restorePoint"}]}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"restorePoint"}],"Extra":1}""")]
    [InlineData("""{"type":"batch","Version":1,"Requests":[{"op":"restorePoint"}]} {}""")]
    [InlineData("""{"type":"cancel"}""")]
    [InlineData("""{"type":"autre"}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("pas du json")]
    public async Task Un_lot_douteux_est_refuse_en_entier(string json) => await AssertRefusedAsync(Frame(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public async Task Un_lot_trop_long_est_refuse()
    {
        var requests = string.Join(',', Enumerable.Repeat("""{"op":"restorePoint"}""", ElevatedProtocol.MaxRequests + 1));
        await AssertRefusedAsync(Frame(Encoding.UTF8.GetBytes($$"""{"type":"batch","Version":1,"Requests":[{{requests}}]}""")));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(ElevatedProtocol.MaxClientMessage + 1)]
    [InlineData(int.MaxValue)]
    public async Task Une_longueur_anormale_est_refusee_sans_attendre_la_suite(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        await AssertRefusedAsync(header);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task Un_message_tronque_est_une_erreur(int kept)
    {
        var frame = ElevatedProtocol.Encode<ClientMessage>(new CancelMessage(), 1000);
        await Assert.ThrowsAsync<ElevatedProtocolException>(() =>
            ElevatedProtocol.ReadAsync<ClientMessage>(new MemoryStream(frame[..kept]), 1000, default));
        Assert.Null(await ElevatedProtocol.ReadAsync<ClientMessage>(new MemoryStream(), 1000, default));
    }

    [Fact]
    public async Task Une_reponse_enorme_est_bornee_au_lieu_de_couper_le_tube()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult<ElevatedResponse>(new()
        {
            Status = ElevatedStatus.Partial,
            Message = new string('m', 2_000_000),
            Issues = [.. Enumerable.Repeat(new ActionIssue(new string('i', 40_000), "r"), 500)],
        }));
        var (responses, _) = await RunAsync([CleanTemp], [handler]);
        Assert.Equal((ElevatedStatus.Partial, 100), (responses[0].Status, responses[0].Issues.Count));
    }

    [Fact]
    public async Task Un_client_ne_peut_pas_envoyer_une_categorie_interdite()
    {
        var responses = await ElevatedClientSession.RunAsync(
            Stream.Null, [new CleanSystemCategoryRequest(CleanupCategoryId.UserTemp)], null, null, default);
        Assert.Equal(ElevatedStatus.Failed, Assert.Single(responses).Status);
    }

    private static async Task AssertRefusedAsync(byte[] raw)
    {
        await using var pipe = await Pipe.CreateAsync();
        var handler = new FakeHandler((_, _, _) => throw new InvalidOperationException("Ne doit jamais être appelé."));
        var worker = ElevatedWorkerSession.RunAsync(pipe.Worker, [handler], default);
        await pipe.Application.WriteAsync(raw);
        Assert.IsType<HelloMessage>(await ElevatedProtocol.ReadAsync<WorkerMessage>(pipe.Application, 1000, default));
        Assert.IsType<RejectedMessage>(await ElevatedProtocol.ReadAsync<WorkerMessage>(pipe.Application, 10_000, default));
        Assert.Equal(WorkerSessionResult.Rejected, await worker.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Empty(handler.Received);
    }

    private static byte[] Frame(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    private static async Task<(IReadOnlyList<ElevatedResponse> Responses, WorkerSessionResult Worker)> RunAsync(
        IReadOnlyList<ElevatedRequest> requests,
        IReadOnlyList<IElevatedRequestHandler> handlers,
        IProgress<OperationProgress>? progress = null,
        ElevatedClientLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        await using var pipe = await Pipe.CreateAsync();
        var worker = ElevatedWorkerSession.RunAsync(pipe.Worker, handlers, default);
        var responses = await ElevatedClientSession.RunAsync(pipe.Application, requests, progress, limits, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(60));
        return (responses, await worker.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private sealed class Pipe : IAsyncDisposable
    {
        public required NamedPipeServerStream Application { get; init; }

        public required NamedPipeClientStream Worker { get; init; }

        public static async Task<Pipe> CreateAsync(int buffer = 65536)
        {
            var name = "pcopt-tests-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, buffer, buffer);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var connection = server.WaitForConnectionAsync();
            await client.ConnectAsync(10_000);
            await connection;
            return new Pipe { Application = server, Worker = client };
        }

        public async ValueTask DisposeAsync()
        {
            await Worker.DisposeAsync();
            await Application.DisposeAsync();
        }
    }

    private sealed class FakeHandler(
        Func<ElevatedRequest, IProgress<OperationProgress>?, CancellationToken, Task<ElevatedResponse>> handle) : IElevatedRequestHandler
    {
        public List<ElevatedRequest> Received { get; } = [];

        public bool CanHandle(ElevatedRequest request) => true;

        public Task<ElevatedResponse> HandleAsync(
            ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Received.Add(request);
            return handle(request, progress, cancellationToken);
        }
    }

    private sealed class Recorder(List<OperationProgress> steps) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => steps.Add(value);
    }
}
