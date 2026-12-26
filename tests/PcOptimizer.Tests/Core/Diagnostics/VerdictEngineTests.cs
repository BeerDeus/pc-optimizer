using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Startup;
using static PcOptimizer.Tests.Core.Diagnostics.Snapshots;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class VerdictEngineTests
{
    private static Verdict Evaluate(DiagnosticSnapshot snapshot) => new VerdictEngine().Evaluate(snapshot);

    private static Finding Only(DiagnosticSnapshot snapshot) => Assert.Single(Evaluate(snapshot).Findings);

    private static void Nothing(DiagnosticSnapshot snapshot) => Assert.Empty(Evaluate(snapshot).Findings);

    private static DiagnosticSnapshot WithDisk(Func<PhysicalDisk, PhysicalDisk> change) =>
        Healthy() with { Disks = [change(Ssd(0, "C:"))] };

    private static DiagnosticSnapshot WithHealth(DiskHealth health) => WithDisk(d => d with { Health = health });

    private static DiagnosticSnapshot WithOs(Func<OsInfo, OsInfo> change)
    {
        var snapshot = Healthy();
        return snapshot with { Os = change(snapshot.Os) };
    }

    // --- Conclusion générale ---

    [Fact]
    public void Un_pc_sain_va_bien_sans_probleme_invente()
    {
        var verdict = Evaluate(Healthy());
        Assert.Equal(OverallState.Good, verdict.State);
        Assert.Equal("Votre PC va bien", verdict.Headline);
        Assert.Empty(verdict.Findings);
        Assert.False(verdict.MainCauseIsHardware);
        Assert.DoesNotContain("pas pu lire", verdict.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Sans_donnees_aucune_regle_ne_se_declenche_et_on_refuse_de_conclure()
    {
        var verdict = Evaluate(Empty());
        Assert.Equal(OverallState.Unknown, verdict.State);
        Assert.Empty(verdict.Findings);
        Assert.StartsWith("Trop peu d'informations", verdict.Summary, StringComparison.Ordinal);
        Assert.Contains("l'espace libre", verdict.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Des_elements_presents_mais_illisibles_ne_declenchent_rien()
    {
        var verdict = Evaluate(Empty() with
        {
            Disks = [new() { Number = 0 }],
            Volumes = [new() { Root = @"C:\", IsSystem = true, DiskNumbers = [0] }, new() { Root = @"D:\" }],
            Processes = [new() { Name = "chrome" }],
            Gpus = [new() { Name = "x" }],
            StartupEntries = null,
        });
        Assert.Empty(verdict.Findings);
        Assert.Equal(OverallState.Unknown, verdict.State);
    }

    [Fact]
    public void Une_sante_de_disque_inconnue_est_signalee_meme_si_le_pc_va_bien()
    {
        var verdict = Evaluate(WithHealth(DiskHealth.Unknown));
        Assert.Equal(OverallState.Good, verdict.State);
        Assert.Contains("l'état de santé du disque de Windows", verdict.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_probleme_trouve_l_emporte_sur_le_manque_de_donnees()
    {
        var verdict = Evaluate(Empty() with { Os = new() { RebootPending = true } });
        Assert.Equal(OverallState.NeedsAttention, verdict.State);
        Assert.Equal("1 point à regarder", verdict.Headline);
        Assert.Contains("pas pu lire", verdict.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Les_causes_sont_triees_par_impact_et_l_ordre_est_stable()
    {
        var snapshot = Healthy() with
        {
            Disks = [Hdd(0, "C:"), Ssd(1, "D:") with { Health = new() { State = HealthState.Unhealthy } }],
            Volumes = [SystemVolume(3, 476), Data(1, 476)],
            Memory = Memory(3.9, 0.3),
            StartupEntries = StartupPrograms(12),
        };
        var findings = Evaluate(snapshot).Findings;
        Assert.Equal(
            [
                "disk.failure.1", FindingIds.SystemOnHdd, FindingIds.MemoryLow, FindingIds.SystemVolumeFull,
                FindingIds.StartupMany, "volume.other.full.D",
            ],
            findings.Select(f => f.Id));
        Assert.Equal(findings.Select(f => f.Impact).Order(), findings.Select(f => f.Impact));
    }

    [Fact]
    public void La_cause_principale_materielle_est_dite_franchement()
    {
        var verdict = Evaluate(Healthy() with { Disks = [Hdd(0, "C:")] });
        Assert.True(verdict.MainCauseIsHardware);
        Assert.Contains("La cause principale est matérielle", verdict.Summary, StringComparison.Ordinal);
        Assert.Contains("Aucun logiciel, y compris celui-ci", verdict.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Une_cause_logicielle_plus_forte_n_est_pas_dite_materielle()
    {
        var verdict = Evaluate(WithHealth(new() { State = HealthState.Warning }) with { Volumes = [SystemVolume(2, 476)] });
        Assert.Equal(FindingIds.SystemVolumeFull, verdict.Findings[0].Id);
        Assert.False(verdict.MainCauseIsHardware);
        Assert.Equal("2 points à regarder", verdict.Headline);
    }

    [Fact]
    public void Une_simple_remarque_laisse_le_pc_en_bon_etat()
    {
        var verdict = Evaluate(Healthy() with { Disks = [Ssd(0, "C:"), Ssd(1, "D:")], Volumes = [SystemVolume(200, 476), Data(2, 476)] });
        Assert.Equal(OverallState.Good, verdict.State);
        Assert.Equal(Impact.Low, Assert.Single(verdict.Findings).Impact);
        Assert.Contains("sans gravité", verdict.Summary, StringComparison.Ordinal);
    }

    // --- Disques ---

    [Theory]
    [InlineData(HealthState.Unhealthy, null, "est en mauvais état")]
    [InlineData(HealthState.Unknown, true, "annonce une panne")]
    [InlineData(HealthState.Healthy, true, "annonce une panne")]
    public void Une_panne_annoncee_est_critique_et_conseille_la_sauvegarde(HealthState state, bool? predicts, string title)
    {
        var verdict = Evaluate(WithHealth(new() { State = state, PredictsFailure = predicts }));
        var finding = Assert.Single(verdict.Findings);
        Assert.Equal((Impact.Critical, FindingKind.Hardware), (finding.Impact, finding.Kind));
        Assert.Contains(title, finding.Title, StringComparison.Ordinal);
        Assert.StartsWith("Sauvegardez vos fichiers maintenant", finding.Recommendation, StringComparison.Ordinal);
        Assert.Equal(OverallState.Urgent, verdict.State);
        Assert.Equal("Sauvegardez vos fichiers maintenant", verdict.Headline);
        Assert.True(verdict.MainCauseIsHardware);
    }

    [Fact]
    public void Un_disque_en_panne_ne_donne_pas_en_plus_usure_et_surchauffe()
    {
        var finding = Only(WithHealth(new()
        {
            State = HealthState.Unhealthy, PredictsFailure = true, WearPercent = 120, PendingSectors = 9, TemperatureCelsius = 90,
        }));
        Assert.Equal("disk.failure.0", finding.Id);
        Assert.Contains(finding.Evidence, e => e.StartsWith("Température", StringComparison.Ordinal));
        Assert.DoesNotContain(finding.Evidence, e => e.Contains("inconnu", StringComparison.Ordinal));
    }

    [Fact]
    public void Un_disque_externe_en_panne_est_aussi_signale() =>
        Assert.Equal("disk.failure.3", Only(Healthy() with
        {
            Disks = [Ssd(0, "C:"), Ssd(3) with { Bus = BusKind.Usb, IsRemovable = true, Health = new() { State = HealthState.Unhealthy } }],
        }).Id);

    [Theory]
    [InlineData(HealthState.Warning, 10, 0L, true)]
    [InlineData(HealthState.Healthy, 90, 0L, true)]
    [InlineData(HealthState.Healthy, 89, 0L, false)]
    [InlineData(HealthState.Unknown, null, 4L, true)]
    [InlineData(HealthState.Unknown, null, null, false)]
    public void Usure_et_signes_de_faiblesse(HealthState state, int? wear, long? errors, bool expected)
    {
        var findings = Evaluate(WithHealth(new() { State = state, WearPercent = wear, UncorrectableErrors = errors })).Findings;
        Assert.Equal(expected ? ["disk.wear.0"] : Array.Empty<string>(), findings.Select(f => f.Id));
        Assert.All(findings, f => Assert.Equal(Impact.Medium, f.Impact));
    }

    [Fact]
    public void Windows_sur_disque_dur_dit_qu_aucun_nettoyage_n_y_changera_rien()
    {
        var finding = Only(Healthy() with { Disks = [Hdd(0, "C:")] });
        Assert.Equal((FindingIds.SystemOnHdd, Impact.High, FindingKind.Hardware), (finding.Id, finding.Impact, finding.Kind));
        Assert.Contains("Aucun nettoyage", finding.Explanation, StringComparison.Ordinal);
        Assert.Contains("SSD", finding.Recommendation, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_disque_dur_de_donnees_ou_mal_identifie_ne_declenche_rien()
    {
        Nothing(Healthy() with { Disks = [Ssd(0, "C:"), Hdd(1, "D:")] });
        Nothing(Healthy() with { Disks = [Hdd(0) with { Bus = BusKind.Virtual }] });
        Nothing(Healthy() with { Disks = [Hdd(0)], Volumes = [SystemVolume(200, 476) with { DiskNumbers = [] }] });
        Nothing(Healthy() with { Disks = [Hdd(0)], Volumes = [SystemVolume(200, 476) with { DiskNumbers = [0, 1] }] });
        Nothing(Healthy() with { Disks = [Hdd(0), Ssd(1)], Volumes = [SystemVolume(200, 476) with { DiskNumbers = [0, 1] }] });
    }

    [Theory]
    [InlineData(BusKind.Nvme, MediaKind.Ssd, 74, null)]
    [InlineData(BusKind.Nvme, MediaKind.Ssd, 75, Impact.Medium)]
    [InlineData(BusKind.Nvme, MediaKind.Ssd, 85, Impact.High)]
    [InlineData(BusKind.Sata, MediaKind.Ssd, 64, null)]
    [InlineData(BusKind.Sata, MediaKind.Ssd, 65, Impact.Medium)]
    [InlineData(BusKind.Sata, MediaKind.Ssd, 72, Impact.High)]
    [InlineData(BusKind.Usb, MediaKind.Ssd, 70, null)]
    [InlineData(BusKind.Unknown, MediaKind.Unknown, 100, null)]
    [InlineData(BusKind.Nvme, MediaKind.Ssd, 0, null)]
    [InlineData(BusKind.Nvme, MediaKind.Ssd, 255, null)]
    public void Temperature_des_disques(BusKind bus, MediaKind media, int celsius, Impact? expected)
    {
        var findings = Evaluate(WithDisk(d => d with
        {
            Bus = bus, Media = media, Health = new() { State = HealthState.Healthy, TemperatureCelsius = celsius },
        })).Findings;
        Assert.Equal(expected, findings.SingleOrDefault()?.Impact);
    }

    [Theory]
    [InlineData(54, null)]
    [InlineData(55, Impact.Medium)]
    [InlineData(62, Impact.High)]
    public void Temperature_d_un_disque_dur(int celsius, Impact? expected)
    {
        var findings = Evaluate(Healthy() with
        {
            Disks = [Ssd(0, "C:"), Hdd(1, "D:") with { Health = new() { State = HealthState.Healthy, TemperatureCelsius = celsius } }],
        }).Findings;
        Assert.Equal(expected, findings.SingleOrDefault()?.Impact);
    }

    // --- Mémoire ---

    [Theory]
    [InlineData(2.9, 2, Impact.High)] // moins de 4 Go : toujours insuffisant
    [InlineData(3.9, 2, null)] // un PC de 4 Go qui n'utilise que la moitié ne souffre pas
    [InlineData(3.9, 1.2, Impact.Medium)]
    [InlineData(3.9, 0.7, Impact.High)]
    [InlineData(5.9, 1, Impact.High)]
    [InlineData(7.8, 1.5, null)] // 8 Go vendus
    public void Memoire_totale_insuffisante(double total, double available, Impact? expected)
    {
        var finding = Evaluate(Healthy() with { Memory = Memory(total, available) }).Findings.SingleOrDefault();
        Assert.Equal(expected, finding?.Impact);
        if (finding is not null)
        {
            Assert.Equal((FindingIds.MemoryLow, FindingKind.Hardware), (finding.Id, finding.Kind));
        }
    }

    [Fact]
    public void Une_petite_memoire_dont_l_occupation_est_inconnue_ne_conclut_que_sous_4_Go()
    {
        Nothing(Healthy() with { Memory = new() { TotalBytes = 6 * Go } });
        Assert.Equal(FindingIds.MemoryLow, Only(Healthy() with { Memory = new() { TotalBytes = 2 * Go } }).Id);
    }

    [Fact]
    public void Un_emplacement_libre_est_mentionne_avec_prudence()
    {
        var memory = Memory(3.9, 0.3);
        Assert.Contains("semble libre", Only(Healthy() with { Memory = memory with { ModuleCount = 1, SlotCount = 2 } }).Recommendation, StringComparison.Ordinal);
        Assert.DoesNotContain("semble libre", Only(Healthy() with { Memory = memory with { ModuleCount = 2, SlotCount = 2 } }).Recommendation, StringComparison.Ordinal);
        Assert.DoesNotContain("semble libre", Only(Healthy() with { Memory = memory }).Recommendation, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_programme_gourmand_est_nomme_et_n_est_pas_un_manque_de_memoire()
    {
        var finding = Only(Healthy() with
        {
            Memory = Memory(15.8, 0.8),
            Processes = [Process("chrome", 2), Process("photoshop", 8, display: "Adobe Photoshop")],
        });
        Assert.Equal((FindingIds.MemoryProgram, FindingKind.Software), (finding.Id, finding.Kind));
        Assert.StartsWith("Adobe Photoshop", finding.Title, StringComparison.Ordinal);
        Assert.Contains("pas un manque de mémoire", finding.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_programme_qui_deborde_sur_un_petit_pc_est_la_vraie_cause() =>
        Assert.Equal(FindingIds.MemoryProgram, Only(Healthy() with
        {
            Memory = Memory(5.9, 0.3), Processes = [Process("fuite", 4)],
        }).Id);

    [Fact]
    public void Une_petite_memoire_pleine_donne_une_seule_cause_qui_nomme_les_programmes()
    {
        var finding = Only(Healthy() with { Memory = Memory(3.9, 0.2), Processes = [Process("chrome", 1.2), Process("teams", 0.7)] });
        Assert.Equal(FindingIds.MemoryLow, finding.Id);
        Assert.Contains(finding.Evidence, e => e.StartsWith("chrome (", StringComparison.Ordinal));
    }

    [Fact]
    public void Beaucoup_de_programmes_ouverts_nomme_les_trois_plus_gros_que_l_on_peut_fermer()
    {
        var finding = Only(Healthy() with
        {
            Memory = Memory(15.8, 0.8),
            Processes =
            [
                Process("svchost", 6.5), Process("Memory Compression", 3), Process("PCOptimizer", 5), Process("a", 1), Process("b", 3),
                Process("c", 2), Process("d", 4),
            ],
        });
        Assert.Equal(FindingIds.MemorySaturated, finding.Id);
        Assert.Contains("d (4\u00A0Go), b (3\u00A0Go) et c (2\u00A0Go)", finding.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("svchost", finding.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Une_grande_memoire_tres_occupee_mais_avec_du_reste_ne_declenche_rien()
    {
        Nothing(Healthy() with { Memory = Memory(63.8, 5) });
        Nothing(Healthy() with { Memory = Memory(15.8, 1.7) });
    }

    [Fact]
    public void La_memoire_reservee_proche_de_la_limite_est_une_saturation() =>
        Assert.Equal(FindingIds.MemorySaturated, Only(Healthy() with
        {
            Memory = Memory(15.8, 6) with { CommitUsedBytes = 19 * Go, CommitLimitBytes = 20 * Go },
        }).Id);

    [Fact]
    public void Des_mesures_de_memoire_absurdes_sont_ignorees()
    {
        Nothing(Healthy() with { Memory = Memory(8, 9) });
        Nothing(Healthy() with { Memory = new() { TotalBytes = 0, AvailableBytes = 0 } });
        Nothing(Healthy() with { Memory = new() { TotalBytes = 16 * Go, AvailableBytes = -1 } });
    }

    // --- Espace disque ---

    [Theory]
    [InlineData(4, 60, Impact.High)] // absolu : moins de 5 Go
    [InlineData(4.9, 30, Impact.High)]
    [InlineData(18, 476, Impact.High)] // relatif : 3,8 %
    [InlineData(19, 476, Impact.High)]
    [InlineData(30, 476, Impact.Medium)]
    [InlineData(9, 40, Impact.Medium)] // 22 % mais moins de 10 Go
    [InlineData(80, 476, null)]
    [InlineData(150, 4000, null)] // 3,75 % d'un très grand disque
    [InlineData(0, 476, Impact.High)]
    public void Disque_c_presque_plein(double free, double total, Impact? expected)
    {
        var finding = Evaluate(Healthy() with { Volumes = [SystemVolume(free, total)] }).Findings.SingleOrDefault();
        Assert.Equal(expected, finding?.Impact);
        if (finding is not null)
        {
            Assert.Equal((FindingKind.Storage, SuggestedScreen.Cleanup), (finding.Kind, finding.Screen));
            Assert.Contains("C:", finding.Title, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Disque_c_plein_et_en_panne_ne_renvoie_pas_vers_le_nettoyage_bloque()
    {
        var verdict = Evaluate(WithHealth(new() { State = HealthState.Unhealthy }) with { Volumes = [SystemVolume(2, 476)] });
        var full = Assert.Single(verdict.Findings, f => f.Id == FindingIds.SystemVolumeFull);
        Assert.Equal(SuggestedScreen.None, full.Screen);
        Assert.Contains("sauvegarde", full.Recommendation, StringComparison.Ordinal);
    }

    [Fact]
    public void Les_petites_partitions_et_les_disques_non_internes_pleins_sont_normaux()
    {
        Nothing(Healthy() with { Volumes = [SystemVolume(200, 476), Data(0, 0.5)] });
        Nothing(Healthy() with { Volumes = [SystemVolume(200, 476), Data(0, 100) with { Kind = VolumeKind.Optical }] });
        Nothing(Healthy() with { Volumes = [SystemVolume(200, 476), Data(0, 100) with { Kind = VolumeKind.Network }] });
        Nothing(Healthy() with { Volumes = [SystemVolume(200, 476), Data(150, 4000)] });
        Nothing(Healthy() with { Volumes = [SystemVolume(200, 476), Data(0, 100) with { FreeBytes = null }] });
    }

    // --- Processeur ---

    [Theory]
    [InlineData(1, 0.1, Impact.Medium)]
    [InlineData(2, null, Impact.Medium)]
    [InlineData(2, 0.9, Impact.High)]
    [InlineData(4, 0.99, null)]
    [InlineData(0, 0.99, null)]
    [InlineData(null, 0.99, null)]
    public void Processeur_faible_seulement_si_demontrable(int? cores, double? load, Impact? expected)
    {
        var finding = Evaluate(Healthy() with { Cpu = new() { Name = "Celeron", LogicalCores = cores, Load = load } }).Findings.SingleOrDefault();
        Assert.Equal(expected, finding?.Impact);
        Assert.Equal(expected is null ? null : FindingKind.Hardware, finding?.Kind);
    }

    [Theory]
    [InlineData(0.29, null)]
    [InlineData(0.30, Impact.Low)]
    [InlineData(0.60, Impact.Medium)]
    [InlineData(double.NaN, null)]
    [InlineData(5.0, null)]
    [InlineData(null, null)]
    public void Programme_qui_occupe_le_processeur(double? load, Impact? expected)
    {
        var finding = Evaluate(Healthy() with { Processes = [Process("jeu", cpu: load)] }).Findings.SingleOrDefault();
        Assert.Equal(expected, finding?.Impact);
        if (finding is not null)
        {
            Assert.StartsWith("jeu", finding.Title, StringComparison.Ordinal);
            Assert.Contains("passager", finding.Explanation, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("MsMpEng", "antivirus")]
    [InlineData("TiWorker", "mise à jour")]
    [InlineData("svchost", "tâche de Windows")]
    public void Windows_au_travail_n_est_qu_une_remarque_et_on_ne_conseille_pas_de_le_fermer(string name, string expected)
    {
        var finding = Only(Healthy() with { Processes = [Process(name, cpu: 0.95)] });
        Assert.Equal((Impact.Low, FindingKind.System), (finding.Impact, finding.Kind));
        Assert.Contains(expected, finding.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("fermez", finding.Recommendation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Le_temps_libre_et_pc_optimizer_ne_sont_pas_des_coupables() =>
        Nothing(Healthy() with { Processes = [Process("Idle", cpu: 0.95), Process("PCOptimizer", cpu: 0.5)] });

    [Theory]
    [InlineData(94, null)]
    [InlineData(95, Impact.Medium)]
    [InlineData(100, Impact.High)]
    [InlineData(126, null)]
    [InlineData(-5, null)]
    public void Temperature_du_processeur(int celsius, Impact? expected) =>
        Assert.Equal(expected, Evaluate(Healthy() with
        {
            Cpu = new() { LogicalCores = 8, TemperatureCelsius = celsius },
        }).Findings.SingleOrDefault()?.Impact);

    // --- Démarrage et système ---

    [Theory]
    [InlineData(9, null)]
    [InlineData(10, Impact.Medium)]
    [InlineData(20, Impact.High)]
    public void Trop_de_programmes_au_demarrage(int count, Impact? expected)
    {
        var finding = Evaluate(Healthy() with { StartupEntries = StartupPrograms(count) }).Findings.SingleOrDefault();
        Assert.Equal(expected, finding?.Impact);
        Assert.Equal(expected is null ? null : SuggestedScreen.Startup, finding?.Screen);
    }

    [Fact]
    public void Seules_les_entrees_actives_existantes_et_modifiables_comptent()
    {
        var entries = StartupPrograms(9)
            .Concat(StartupPrograms(10).Select(e => e with { IsEnabled = false }))
            .Concat(StartupPrograms(10).Select(e => e with { TargetMissing = true }))
            .Concat(StartupPrograms(10).Select(e => e with { ProtectedReason = "antivirus" }));
        Nothing(Healthy() with { StartupEntries = [.. entries] });
    }

    [Theory]
    [InlineData(13, null)]
    [InlineData(14, Impact.Low)]
    [InlineData(30, Impact.Medium)]
    public void Longue_duree_sans_redemarrage(int days, Impact? expected) =>
        Assert.Equal(expected, Evaluate(WithOs(o => o with { Uptime = TimeSpan.FromDays(days) })).Findings.SingleOrDefault()?.Impact);

    [Fact]
    public void Le_demarrage_rapide_est_explique_seulement_s_il_est_actif()
    {
        var fast = Only(WithOs(o => o with { Uptime = TimeSpan.FromDays(40), FastStartupEnabled = true }));
        Assert.Contains("démarrage rapide", fast.Recommendation, StringComparison.Ordinal);
        var unknown = Only(WithOs(o => o with { Uptime = TimeSpan.FromDays(40), FastStartupEnabled = null }));
        Assert.DoesNotContain("démarrage rapide", unknown.Recommendation + unknown.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Redemarrage_en_attente_et_longue_duree_ne_font_qu_une_cause()
    {
        var finding = Only(WithOs(o => o with { Uptime = TimeSpan.FromDays(40), RebootPending = true }));
        Assert.Equal((FindingIds.RebootPending, Impact.Medium), (finding.Id, finding.Impact));
        Assert.Contains("40\u00A0jours", finding.Explanation, StringComparison.Ordinal);
    }

    private static DiagnosticSnapshot Windows10(string? name = "Windows 10 Famille", int? build = 19045) =>
        WithOs(o => o with { Name = name, Build = build, DisplayVersion = "22H2" });

    [Fact]
    public void Windows_10_n_est_plus_pris_en_charge()
    {
        var finding = Only(Windows10());
        Assert.Equal(FindingIds.Windows10Support, finding.Id);
        Assert.Contains("14 octobre 2025", finding.Explanation, StringComparison.Ordinal);
        Assert.Contains("ESU", finding.Recommendation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Windows 10 Enterprise LTSC 2021", 19044)]
    [InlineData("Windows Server 2019 Standard", 17763)]
    [InlineData("Windows 10 IoT Enterprise", 19045)]
    [InlineData("Windows 10 Pro", 22631)] // nom resté « Windows 10 » dans le registre d'un Windows 11
    [InlineData("Windows 10 Pro Insider Preview", 19577)]
    [InlineData("Windows 11 Famille", 27900)]
    [InlineData("Windows 10 Pro", null)]
    [InlineData(null, 19045)]
    public void Editions_particulieres_preversions_et_inconnues_ne_declenchent_rien(string? name, int? build) =>
        Nothing(Windows10(name, build));

    [Fact]
    public void Avant_la_date_de_fin_windows_10_est_pris_en_charge() =>
        Nothing(Windows10() with { TakenAt = new(2025, 10, 13, 12, 0, 0, TimeSpan.Zero) });

    [Theory]
    [InlineData("Économie d'énergie", false, true)]
    [InlineData("Économies d’énergie", false, true)]
    [InlineData("Power saver", false, true)]
    [InlineData("Économie d'énergie", true, false)]
    [InlineData("Économie d'énergie", null, false)]
    [InlineData("Utilisation normale", false, false)]
    [InlineData("Performances élevées", false, false)]
    [InlineData(null, false, false)]
    public void Economie_d_energie_sur_pc_fixe(string? plan, bool? laptop, bool expected) =>
        Assert.Equal(
            expected ? [FindingIds.PowerSaver] : Array.Empty<string>(),
            Evaluate(WithOs(o => o with { PowerPlan = plan, IsLaptop = laptop })).Findings.Select(f => f.Id));

    // --- Qualité des textes ---

    [Fact]
    public void Toutes_les_causes_ont_un_identifiant_unique_un_titre_et_des_phrases_correctes()
    {
        var all = Evaluate(Healthy() with
        {
            Disks = [Hdd(0, "C:") with { Health = new() { State = HealthState.Warning, TemperatureCelsius = 70 } }, Ssd(1) with { Health = new() { State = HealthState.Unhealthy } }],
            Volumes = [SystemVolume(2, 476), Data(1, 476)],
            Memory = Memory(2, 0.1),
            Cpu = new() { LogicalCores = 2, Load = 1, TemperatureCelsius = 100 },
            Processes = [Process("jeu", 0.5, 0.9)],
            StartupEntries = StartupPrograms(25),
            Os = Windows10().Os with { RebootPending = true, PowerPlan = "Économie d'énergie" },
        }).Findings;
        Assert.Equal(14, all.Count);
        Assert.Equal(all.Count, all.Select(f => f.Id).Distinct().Count());
        Assert.All(all, f =>
        {
            Assert.False(f.Title.EndsWith('.'), f.Title);
            Assert.True(f.Explanation.EndsWith('.'), f.Explanation);
            Assert.True(f.Recommendation?.EndsWith('.'), f.Recommendation);
            Assert.DoesNotContain('!', f.Title + f.Explanation + f.Recommendation);
            Assert.NotEmpty(f.Evidence);
        });
    }
}
