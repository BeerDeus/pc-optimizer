using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Diagnostics;
using static PcOptimizer.Tests.Core.Diagnostics.Snapshots;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class PriorityActionsTests
{
    private static IReadOnlyList<PriorityAction> Build(DiagnosticSnapshot snapshot, IReadOnlyList<CategoryAnalysis>? cleanup = null) =>
        PriorityActions.Build(new VerdictEngine().Evaluate(snapshot), snapshot, cleanup);

    private static CategoryAnalysis Category(
        double? go,
        bool recommended = true,
        bool selected = false,
        CategoryAvailability availability = CategoryAvailability.Available) => new()
    {
        Category = new()
        {
            Id = CleanupCategoryId.BrowserCache,
            Name = "n",
            Explanation = "e",
            Risk = RiskLevel.None,
            Reversibility = Reversibility.Regenerated,
            Recommended = recommended,
            SelectedByDefault = selected,
        },
        Availability = availability,
        EstimatedBytes = go is null ? null : (long)(go * Go),
    };

    [Fact]
    public void Un_pc_sain_n_a_aucune_action() => Assert.Empty(Build(Healthy()));

    [Fact]
    public void Sans_analyse_le_gain_est_a_mesurer()
    {
        var action = Assert.Single(Build(Healthy() with { Volumes = [SystemVolume(4, 476)] }));
        Assert.Equal((null, "Gain à mesurer", SuggestedScreen.Cleanup), (action.EstimatedGainBytes, action.GainText, action.Screen));
        Assert.Equal("Libérer de la place sur C:", action.Title);
    }

    [Fact]
    public void Le_gain_n_additionne_que_les_categories_conseillees_et_mesurees()
    {
        var action = Assert.Single(Build(Healthy() with { Volumes = [SystemVolume(4, 476)] },
        [
            Category(4), Category(0.1, recommended: false, selected: true), Category(20, recommended: false),
            Category(null, availability: CategoryAvailability.SizeUnknown), Category(9, availability: CategoryAvailability.Blocked),
        ]));
        Assert.Equal((long)(4 * Go) + (long)(0.1 * Go), action.EstimatedGainBytes);
        Assert.Equal("Gain estimé : environ 4,1\u00A0Go", action.GainText);
    }

    [Fact]
    public void Un_nettoyage_important_est_propose_meme_si_le_disque_n_est_pas_plein()
    {
        Assert.Equal(PriorityActions.CleanupId, Assert.Single(Build(Healthy(), [Category(3)])).Id);
        Assert.Empty(Build(Healthy(), [Category(0.2)]));
    }

    [Fact]
    public void Trois_actions_au_plus_dans_l_ordre_du_verdict()
    {
        var actions = Build(Healthy() with
        {
            Disks = [Hdd(0, "C:")], Memory = Memory(3.9, 0.2), StartupEntries = StartupPrograms(30), Volumes = [SystemVolume(4, 476)],
        }, [Category(3)]);
        Assert.Equal([FindingIds.SystemOnHdd, FindingIds.MemoryLow, PriorityActions.CleanupId], actions.Select(a => a.Id));
        Assert.Equal(PriorityActions.FasterPc, actions[0].GainText);
    }

    [Fact]
    public void Avec_un_disque_systeme_en_panne_la_sauvegarde_passe_seule_sans_nettoyage_ni_deplacement()
    {
        var actions = Build(Healthy() with
        {
            Disks = [Ssd(0, "C:") with { Health = new() { State = HealthState.Unhealthy } }, Ssd(1, "D:")],
            Volumes = [SystemVolume(2, 476), Data(400, 900)],
        }, [Category(10)]);
        var action = Assert.Single(actions);
        Assert.Equal("Sauvegarder vos fichiers maintenant", action.Title);
        Assert.Equal(SuggestedScreen.Diagnostic, action.Screen);
        Assert.Null(action.EstimatedGainBytes);
    }

    [Fact]
    public void Un_autre_disque_spacieux_et_sain_permet_de_proposer_un_deplacement()
    {
        var full = Healthy() with { Disks = [Ssd(0, "C:"), Ssd(1, "D:")], Volumes = [SystemVolume(4, 476), Data(400, 900)] };
        Assert.Contains(Build(full), a => a.Id == PriorityActions.MoveId && a.Title.EndsWith("D:", StringComparison.Ordinal) && a.Screen == SuggestedScreen.Move);

        DiagnosticSnapshot[] unsuitable =
        [
            full with { Volumes = [SystemVolume(4, 476), Data(400, 900, disk: 0)] }, // même disque physique
            full with { Volumes = [SystemVolume(4, 476), Data(400, 900) with { FileSystem = "exFAT" }] },
            full with { Volumes = [SystemVolume(4, 476), Data(400, 900) with { Kind = VolumeKind.Removable }] },
            full with { Volumes = [SystemVolume(4, 476), Data(20, 900)] },
            full with { Disks = [Ssd(0, "C:")] }, // disque non identifié
            full with { Disks = [Ssd(0, "C:"), Ssd(1, "D:") with { Health = new() { State = HealthState.Warning } }] },
        ];
        Assert.All(unsuitable, s => Assert.DoesNotContain(Build(s), a => a.Id == PriorityActions.MoveId));
    }

    [Fact]
    public void Deux_causes_au_meme_remede_ne_donnent_qu_une_action()
    {
        var hot = new DiskHealth { State = HealthState.Healthy, TemperatureCelsius = 90 };
        var actions = Build(Healthy() with
        {
            Disks = [Ssd(0, "C:") with { Health = hot }, Ssd(1, "D:") with { Health = hot }],
            Cpu = new() { LogicalCores = 8, TemperatureCelsius = 101 },
        });
        Assert.Equal("Aérer et dépoussiérer le PC", Assert.Single(actions).Title);
    }

    [Fact]
    public void Un_processeur_faible_n_a_pas_d_action_trompeuse() =>
        Assert.Empty(Build(Healthy() with { Cpu = new() { LogicalCores = 2 } }));
}
