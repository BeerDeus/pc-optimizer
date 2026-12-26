using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.Tests.Windows.Startup;

public class SetMachineStartupEntryHandlerTests
{
    private readonly FakeStartup _startup = new();

    private Task<ElevatedResponse> Send(string id, bool enabled, CancellationToken cancellationToken = default) =>
        new SetMachineStartupEntryHandler(_startup, _startup)
            .HandleAsync(new SetMachineStartupEntryRequest(id, enabled), null, cancellationToken);

    [Fact]
    public async Task Entree_machine_modifiee_et_verifiee()
    {
        var response = await Send("RegistryMachine|Appli", false);
        Assert.Equal(ElevatedStatus.Succeeded, response.Status);
        Assert.Equal("« Appli » est maintenant désactivé au démarrage.", response.Message);
        Assert.Equal(1, response.ProcessedCount);
        Assert.Equal(1, _startup.Writes);
    }

    [Fact]
    public async Task Etat_deja_correct_sans_ecriture()
    {
        var response = await Send("RegistryMachine|Appli", true);
        Assert.Equal(ElevatedStatus.Succeeded, response.Status);
        Assert.Equal(0, response.ProcessedCount);
        Assert.Equal(0, _startup.Writes);
    }

    [Theory]
    [InlineData("RegistryUser|Perso")]
    [InlineData("FolderUser|x.lnk")]
    [InlineData(@"PackagedApp|p\t")]
    [InlineData("RegistryMachine|Antivirus")]
    [InlineData("RegistryMachine|Inconnue")]
    [InlineData("RegistryMachine|appli")]
    [InlineData("RegistryMachine|Menteuse")]
    [InlineData("n'importe quoi")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Demande_refusee_sans_ecriture(string? id)
    {
        var response = await Send(id!, false);
        Assert.Equal(ElevatedStatus.Failed, response.Status);
        Assert.False(string.IsNullOrWhiteSpace(response.Message));
        Assert.Equal(0, _startup.Writes);
    }

    [Fact]
    public async Task Changement_non_enregistre_annonce_comme_un_echec()
    {
        _startup.IgnoreWrites = true;
        Assert.Equal(ElevatedStatus.Failed, (await Send("RegistryMachine|Appli", false)).Status);
    }

    [Fact]
    public async Task Erreur_d_ecriture_rendue_lisible()
    {
        _startup.WriteError = new UnauthorizedAccessException("refus");
        var response = await Send("RegistryMachine|Appli", false);
        Assert.Equal(ElevatedStatus.Failed, response.Status);
        Assert.Equal("refus", response.Message);
    }

    [Fact]
    public async Task Annulation_avant_ecriture()
    {
        var response = await Send("RegistryMachine|Appli", false, new CancellationToken(canceled: true));
        Assert.Equal(ElevatedStatus.Cancelled, response.Status);
        Assert.Equal(0, _startup.Writes);
    }

    [Fact]
    public async Task Seule_la_demande_prevue_est_acceptee()
    {
        var handler = new SetMachineStartupEntryHandler(_startup, _startup);
        Assert.True(handler.CanHandle(new SetMachineStartupEntryRequest("x", true)));
        Assert.False(handler.CanHandle(new SetHibernationRequest(true)));
        await Assert.ThrowsAsync<ArgumentException>(
            () => handler.HandleAsync(new SetHibernationRequest(true), null, CancellationToken.None));
    }

    private sealed class FakeStartup : IStartupInventory, IStartupWriter
    {
        private readonly List<StartupEntry> _entries =
        [
            Entry("RegistryMachine|Appli", StartupSource.RegistryMachine),
            Entry("RegistryMachine|Antivirus", StartupSource.RegistryMachine) with { ProtectedReason = "Il protège votre PC." },
            Entry("RegistryUser|Perso", StartupSource.RegistryUser),
            Entry("RegistryMachine|Menteuse", StartupSource.RegistryUser),
        ];

        public int Writes { get; private set; }

        public bool IgnoreWrites { get; set; }

        public Exception? WriteError { get; set; }

        public Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<StartupEntry>>([.. _entries]);
        }

        public void SetEnabled(StartupEntry entry, bool enabled)
        {
            Writes++;
            if (WriteError is not null)
            {
                throw WriteError;
            }

            if (!IgnoreWrites)
            {
                _entries[_entries.FindIndex(e => e.Id == entry.Id)] = entry with { IsEnabled = enabled };
            }
        }

        private static StartupEntry Entry(string id, StartupSource source) =>
            new() { Id = id, Name = id[(id.IndexOf('|') + 1)..], Source = source, IsEnabled = true };
    }
}
