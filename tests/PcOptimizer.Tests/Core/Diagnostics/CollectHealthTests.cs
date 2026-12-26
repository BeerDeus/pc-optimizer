using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectHealthTests
{
    private static HealthState State(DiskHealthReadings readings) => DiskHealthEvaluator.Evaluate(readings).State;

    [Fact]
    public void Aucune_source_donne_inconnu() => Assert.Equal(DiskHealth.Unknown, DiskHealthEvaluator.Evaluate(new()));

    [Fact]
    public void Une_temperature_seule_ne_prouve_pas_la_bonne_sante() =>
        Assert.Equal(HealthState.Unknown, State(new() { TemperatureCelsius = 35, Counters = new() { WearPercent = 1 } }));

    [Fact]
    public void Chaque_source_fiable_suffit_pour_dire_sain()
    {
        Assert.Equal(HealthState.Healthy, State(new() { Nvme = CollectBuffers.Nvme() }));
        Assert.Equal(HealthState.Healthy, State(new() { PredictsFailure = false }));
        Assert.Equal(HealthState.Healthy, State(new() { WindowsStatus = HealthState.Healthy }));
        Assert.Equal(HealthState.Healthy, State(new() { Ata = CollectBuffers.Ata((5, 100, 0)) }));
        Assert.Equal(HealthState.Unknown, State(new() { Ata = CollectBuffers.Ata((9, 100, 50)) }));
    }

    [Fact]
    public void Un_disque_virtuel_n_est_jamais_declare_sain()
    {
        Assert.Equal(
            HealthState.Unknown, State(new() { IsVirtual = true, WindowsStatus = HealthState.Healthy, PredictsFailure = false }));
        Assert.Equal(HealthState.Unhealthy, State(new() { IsVirtual = true, WindowsStatus = HealthState.Unhealthy }));
    }

    [Fact]
    public void Panne_annoncee_plus_forte_que_tout()
    {
        Assert.Equal(HealthState.Unhealthy, State(new() { PredictsFailure = true, WindowsStatus = HealthState.Healthy }));
        Assert.Equal(HealthState.Unhealthy, State(new() { WindowsStatus = HealthState.Unhealthy, Nvme = CollectBuffers.Nvme() }));
        var health = DiskHealthEvaluator.Evaluate(new() { Nvme = CollectBuffers.Nvme(warning: 8), PredictsFailure = false });
        Assert.Equal(HealthState.Unhealthy, health.State);
        Assert.True(health.PredictsFailure);
    }

    [Fact]
    public void Signes_d_usure_a_surveiller()
    {
        Assert.Equal(HealthState.Healthy, State(new() { Nvme = CollectBuffers.Nvme(wear: 89) }));
        Assert.Equal(HealthState.Warning, State(new() { Nvme = CollectBuffers.Nvme(wear: 90) }));
        Assert.Equal(HealthState.Warning, State(new() { Nvme = CollectBuffers.Nvme(warning: 2) }));
        Assert.Equal(HealthState.Warning, State(new() { Nvme = CollectBuffers.Nvme(warning: 16) }));
        Assert.Equal(HealthState.Warning, State(new() { Nvme = CollectBuffers.Nvme(mediaErrors: 1) }));
        Assert.Equal(HealthState.Warning, State(new() { WindowsStatus = HealthState.Warning, PredictsFailure = false }));
        foreach (var id in new byte[] { 5, 187, 197, 198 })
        {
            Assert.Equal(HealthState.Warning, State(new() { Ata = CollectBuffers.Ata((id, 100, 1)), PredictsFailure = false }));
        }

        Assert.Equal(HealthState.Warning, State(new() { Counters = new() { UncorrectedErrors = 2 } }));
    }

    [Fact]
    public void L_usure_n_est_lue_que_sur_un_SSD()
    {
        var ata = CollectBuffers.Ata((231, 5, 0), (5, 100, 0));
        Assert.Equal(95, DiskHealthEvaluator.Evaluate(new() { Ata = ata, Media = MediaKind.Ssd }).WearPercent);
        var hdd = DiskHealthEvaluator.Evaluate(new() { Ata = ata, Media = MediaKind.Hdd, Counters = new() { WearPercent = 99 } });
        Assert.Null(hdd.WearPercent);
        Assert.Equal(HealthState.Healthy, hdd.State);
    }

    [Fact]
    public void Fusion_garde_le_pire_et_complete_les_valeurs()
    {
        var standard = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 30, WearPercent = 4, PredictsFailure = false };
        var deep = new DiskHealth { State = HealthState.Unknown, PendingSectors = 2, PowerOnHours = 900 };
        var merged = DiskHealthEvaluator.Merge(standard, deep);
        Assert.Equal(HealthState.Warning, merged.State);
        Assert.Equal(30, merged.TemperatureCelsius);
        Assert.Equal(4, merged.WearPercent);
        Assert.Equal(2, merged.PendingSectors);
        Assert.Equal(900, merged.PowerOnHours);
        Assert.False(merged.PredictsFailure);
        Assert.Null(merged.ReallocatedSectors);

        var failing = new DiskHealth { State = HealthState.Unhealthy, PredictsFailure = true };
        Assert.Equal(HealthState.Unhealthy, DiskHealthEvaluator.Merge(failing, standard).State);
        Assert.Equal(HealthState.Unhealthy, DiskHealthEvaluator.Merge(standard, failing).State);
        Assert.Equal(DiskHealth.Unknown, DiskHealthEvaluator.Merge(DiskHealth.Unknown, DiskHealth.Unknown));
    }

    [Fact]
    public void Fusion_d_une_photographie_actualise_les_donnees_manquantes()
    {
        var snapshot = new DiagnosticSnapshot
        {
            TakenAt = DateTimeOffset.UnixEpoch,
            Disks = [new PhysicalDisk { Number = 0, Model = "WDC" }, new PhysicalDisk { Number = 1 }],
            StartupEntries = [],
            Os = new OsInfo { IsLaptop = false },
        };
        snapshot = snapshot with { Unavailable = UnavailableReadings.Describe(snapshot, ["Carte graphique"]) };
        Assert.Equal(
            ["Carte graphique", "État de santé du disque 0 (WDC)", "État de santé du disque 1", UnavailableReadings.CpuTemperature],
            snapshot.Unavailable);

        var merged = DiskHealthEvaluator.Merge(snapshot, new DeepDiagnostics
        {
            CpuTemperatureCelsius = 51,
            DiskHealthByNumber = new Dictionary<int, DiskHealth>
            {
                [0] = new() { State = HealthState.Healthy },
                [7] = new() { State = HealthState.Unhealthy },
            },
        });
        Assert.True(merged.IncludesDeepData);
        Assert.Equal(51, merged.Cpu.TemperatureCelsius);
        Assert.Equal(HealthState.Healthy, merged.Disks[0].Health.State);
        Assert.Equal(2, merged.Disks.Count);
        Assert.Equal(["Carte graphique", "État de santé du disque 1"], merged.Unavailable);
    }

    [Fact]
    public void Volumes_muets_nommes_mais_pas_les_lecteurs_vides()
    {
        var snapshot = new DiagnosticSnapshot
        {
            TakenAt = DateTimeOffset.UnixEpoch,
            Volumes =
            [
                new VolumeInfo { Root = @"C:\", Kind = VolumeKind.Fixed, TotalBytes = 10, FreeBytes = 5 },
                new VolumeInfo { Root = @"D:\", Kind = VolumeKind.Optical },
                new VolumeInfo { Root = @"Z:\", Kind = VolumeKind.Network },
            ],
        };
        var labels = UnavailableReadings.Describe(snapshot, [UnavailableReadings.Storage]);
        Assert.Single(labels, UnavailableReadings.Storage);
        Assert.Contains("Contenu du disque Z: (pas de réponse)", labels);
        Assert.Contains(UnavailableReadings.Startup, labels);
        Assert.DoesNotContain(labels, l => l.Contains("C:") || l.Contains("D:"));
    }
}
