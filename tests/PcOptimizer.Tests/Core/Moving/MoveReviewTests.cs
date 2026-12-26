using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>
/// Défauts prouvés par la relecture indépendante. Chaque test a d'abord été rouge sur l'ancien code.
/// </summary>
public class MoveReviewTests
{
    public static TheoryData<string> Scenarios => ["dossier connu", "dossier", "dossier avec lien", "fichier"];

    public static TheoryData<string, bool> AlteredBeforeCancel => new()
    {
        { "dossier", false }, { "dossier", true }, { "fichier", false }, { "fichier", true }, { "dossier connu", false },
    };

    [Theory]
    [MemberData(nameof(AlteredBeforeCancel))]
    public async Task B1_original_altere_avant_l_annulation_la_copie_verifiee_est_gardee(string scenario, bool emptied)
    {
        using var bench = MoveBench.Create(scenario);
        var session = await StopAfterCopyAsync(bench);
        var suffix = Suffix(scenario);
        var content = bench.Disk.ReadText(bench.Source + suffix);
        bench.Disk.AddFile(bench.Source + suffix, emptied ? string.Empty : new string('?', content.Length));

        var report = await session.RollbackAsync((await session.OnlyJobAsync()).Id);
        Assert.Contains(bench.Disk.AllFiles(), f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal) && f.Value == content);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        var kept = Assert.Single(report.Issues, i => i.Reason.Contains("différents", StringComparison.Ordinal));
        Assert.True(bench.Disk.Exists(kept.Item), "Le compte rendu doit dire où est l'exemplaire gardé : " + kept.Item);
        Assert.NotEqual(VerificationState.Verified, report.Verification.State);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task B1_original_altere_pendant_l_interruption_la_copie_precedente_est_gardee(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        await StopAfterCopyAsync(bench);
        var suffix = Suffix(scenario);
        var content = bench.Disk.ReadText(bench.Source + suffix);
        bench.Disk.AddFile(bench.Source + suffix, string.Empty, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        var next = bench.Start();
        var report = await next.ResumeAsync((await next.OnlyJobAsync()).Id);
        Assert.Contains(bench.Disk.AllFiles(), f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal) && f.Value == content);
        Assert.Contains(report.Issues, i => i.Reason.Contains("copie précédente", StringComparison.Ordinal));
        Assert.Equal(string.Empty, bench.Disk.ReadText(bench.Destination + suffix));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task B1_original_illisible_a_la_reprise_l_ancienne_copie_reste(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        await StopAfterCopyAsync(bench);
        var suffix = Suffix(scenario);
        var content = bench.Disk.ReadText(bench.Source + suffix);
        bench.Disk.AddFile(bench.Source + suffix, "autre", new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        var next = bench.Start();
        next.Files.Locked.Add(bench.Source + suffix);
        Assert.Equal(ActionOutcome.Failed, (await next.ResumeAsync((await next.OnlyJobAsync()).Id)).Outcome);
        Assert.Contains(bench.Disk.AllFiles(), f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal) && f.Value == content);
    }

    [Theory]
    [InlineData("dossier", false)]
    [InlineData("dossier", true)]
    [InlineData("fichier", false)]
    [InlineData("fichier", true)]
    public async Task B1_copie_pas_encore_validee_mais_original_altere(string scenario, bool resume)
    {
        // Coupure entre la fin de la copie et sa validation : l'exemplaire est complet, mais rien ne le dit.
        using var bench = MoveBench.Create(scenario);
        await CrashAfterAsync(bench, scenario == "fichier" ? "\\contenu" : "\\Sous\\rapport.txt", "copie");
        var content = bench.Disk.ReadText(bench.Source + Suffix(scenario));
        bench.Disk.AddFile(bench.Source + Suffix(scenario), string.Empty);

        var session = bench.Start();
        var id = (await session.OnlyJobAsync()).Id;
        var report = resume ? await session.ResumeAsync(id) : await session.RollbackAsync(id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Reason.Contains("peut-être incomplèt", StringComparison.Ordinal) || i.Reason.Contains("peut-être incomplet", StringComparison.Ordinal));
        Assert.Contains(bench.Disk.AllFiles(), f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal) && f.Value == content);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task I1_disque_cible_debranche_a_chaque_ecriture_du_retour(string scenario)
    {
        using var reference = MoveBench.Create(scenario);
        var counting = reference.Start();
        await counting.MoveAsync(reference.Request);
        var first = counting.Faults.Count + 1;
        await counting.RollbackAsync((await counting.OnlyJobAsync()).Id);
        foreach (var n in FaultSampling.Operations(counting.Faults.Log, first))
        {
            foreach (var after in new[] { false, true })
            {
                using var bench = MoveBench.Create(scenario);
                var volume = bench.Disk.Volumes['D'];
                var session = bench.Start();
                await session.MoveAsync(bench.Request);
                Unplug(session, bench, 'D', n, after);
                var report = await session.RollbackAsync((await session.OnlyJobAsync()).Id);
                AssertHonest(report, bench, 'D');
                AssertNoFalseFinding(session, n);
                bench.Disk.Volumes['D'] = volume;
                bench.AssertNothingLost();
                if (report.Outcome == ActionOutcome.Succeeded)
                {
                    bench.AssertRolledBack();
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task I1_disque_source_debranche_a_chaque_ecriture_de_la_confirmation(string scenario)
    {
        using var reference = MoveBench.Create(scenario);
        var counting = reference.Start();
        await counting.MoveAsync(reference.Request);
        var first = counting.Faults.Count + 1;
        await counting.FinalizeAsync((await counting.OnlyJobAsync()).Id);
        foreach (var n in FaultSampling.Operations(counting.Faults.Log, first))
        {
            foreach (var after in new[] { false, true })
            {
                using var bench = MoveBench.Create(scenario);
                var volume = bench.Disk.Volumes['C'];
                var session = bench.Start();
                await session.MoveAsync(bench.Request);
                Unplug(session, bench, 'C', n, after);
                var report = await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
                AssertHonest(report, bench, 'C');
                AssertNoFalseFinding(session, n);
                bench.Disk.Volumes['C'] = volume;
                bench.AssertNothingLost();
                if (report.Outcome == ActionOutcome.Succeeded)
                {
                    bench.AssertCompleted();
                }
            }
        }
    }

    [Fact]
    public async Task I1_disque_cible_debranche_pendant_une_annulation()
    {
        using var bench = MoveBench.Create("dossier");
        using var cancellation = new CancellationTokenSource();
        var session = bench.Start();
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal Verified")
            {
                cancellation.Cancel();
            }
            else if (name == "journal RollbackStarted")
            {
                bench.Disk.Volumes.Remove('D');
            }
        };
        var volume = bench.Disk.Volumes['D'];
        var report = await session.MoveAsync(bench.Request, cancellation.Token);
        Assert.Equal(ActionOutcome.Cancelled, report.Outcome);
        Assert.Contains("n'a pas pu être retirée", report.Summary, StringComparison.Ordinal);
        Assert.Equal(MoveStage.RollingBack, (await session.OnlyJobAsync()).Stage);
        bench.Disk.Volumes['D'] = volume;
        session.Faults.AfterEffect = null;
        await session.ResumeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertRolledBack();
    }

    [Theory]
    [InlineData("dossier connu")]
    [InlineData("dossier avec lien")]
    public async Task I2_le_recapitulatif_du_retour_annonce_le_travail_recent(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var calm = (await session.Service.SimulateRollbackAsync(job.Id, default)).Recap;
        Assert.Contains(calm.Lines, l => l.Label == "Travail récent" && l.Value.StartsWith("Aucun", StringComparison.Ordinal));
        Assert.Equal(Reversibility.Irreversible, calm.Reversibility);

        bench.Disk.AddFile(bench.Destination + @"\Sous\rapport.txt", "écrit hier", new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        bench.Disk.AddFile(bench.Destination + @"\Sous\nouveau.txt", "créé hier");
        bench.Disk.AddFile(bench.Destination + @"\autre.txt", "créé hier");
        var recap = (await session.Service.SimulateRollbackAsync(job.Id, default)).Recap;
        Assert.True(recap.CanConfirm);
        Assert.Contains(recap.Lines, l => l.Label == "Travail récent" && l.Value.Contains("1 modifié", StringComparison.Ordinal) && l.Value.Contains("2 nouveau", StringComparison.Ordinal));
        Assert.Contains(recap.Warnings, w => w.Contains(bench.Destination, StringComparison.Ordinal) && w.Contains("nouveau.txt", StringComparison.Ordinal) && w.Contains("ne seront plus", StringComparison.Ordinal));
        Assert.True(recap.Risk >= RiskLevel.Medium);

        bench.Disk.Volumes.Remove('D');
        var missing = (await session.Service.SimulateRollbackAsync(job.Id, default)).Recap;
        Assert.Contains(missing.Warnings, w => w.Contains("uniquement sur ce disque", StringComparison.Ordinal) && w.Contains("ne l'effacez pas", StringComparison.Ordinal));
        Assert.True(missing.Risk >= RiskLevel.Medium);
    }

    [Fact]
    public async Task I3_la_verification_du_retour_controle_chaque_original()
    {
        // Sans lien, l'ancien emplacement est toujours celui de l'utilisateur : il a pu y supprimer un fichier.
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        File.Delete(bench.Disk.Host(bench.Source + @"\Sous\rapport.txt"));
        var report = await session.RollbackAsync(job.Id);
        Assert.Equal(VerificationState.Mismatch, report.Verification.State);
        Assert.Contains("1 ", report.Verification.Message, StringComparison.Ordinal);
        bench.AssertNothingLost();
    }

    /// <summary>L'ancien emplacement est alors un lien vers la copie : ses fichiers ne sont pas des originaux.</summary>
    [Fact]
    public async Task B1_final_dossier_mis_de_cote_supprime_le_retour_est_refuse()
    {
        using var bench = MoveBench.Create("dossier avec lien");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var confirmed = (await session.Service.SimulateRollbackAsync(job.Id, default)).Confirm();
        foreach (var file in Directory.GetFiles(bench.Disk.Host(bench.Aside(job)), "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(bench.Disk.Host(bench.Aside(job)), recursive: true);

        Assert.False((await session.Service.SimulateRollbackAsync(job.Id, default)).Recap.CanConfirm);
        var report = await session.Service.RollbackAsync(confirmed, null, default);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.DoesNotContain("sont présents", report.Summary + report.Verification.Message, StringComparison.Ordinal);
        Assert.Equal(MoveStage.AwaitingConfirmation, (await session.OnlyJobAsync()).Stage);
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Theory]
    [InlineData("dossier connu")]
    [InlineData("dossier avec lien")]
    public async Task I3_beaucoup_d_originaux_manquants_la_copie_reste_en_service(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var confirmed = (await session.Service.SimulateRollbackAsync(job.Id, default)).Confirm();
        var root = scenario == "dossier avec lien" ? bench.Aside(job) : bench.Source;
        File.Delete(bench.Disk.Host(root + @"\Sous\rapport.txt"));
        File.Delete(bench.Disk.Host(root + @"\lettre été.txt"));

        Assert.False((await session.Service.SimulateRollbackAsync(job.Id, default)).Recap.CanConfirm);
        Assert.Equal(ActionOutcome.Failed, (await session.Service.RollbackAsync(confirmed, null, default)).Outcome);
        Assert.Equal(MoveStage.AwaitingConfirmation, (await session.OnlyJobAsync()).Stage);
        bench.AssertOriginalsAt(bench.Destination);
        Assert.True(scenario == "dossier avec lien" ? bench.Disk.Links.ContainsKey(bench.Source) : bench.Disk.KnownFolders[KnownFolderId.Documents] == bench.Destination);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task I4_copie_abimee_entre_le_nom_final_et_la_reprise(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        await CrashAfterAsync(bench, "journal PromoteDone");
        var suffix = Suffix(scenario);
        var content = bench.Disk.ReadText(bench.Destination + suffix);
        bench.Disk.AddFile(bench.Destination + suffix, '#' + content[1..]);

        var session = bench.Start();
        var job = await session.OnlyJobAsync();
        var report = await session.ResumeAsync(job.Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("nnulez", report.Summary, StringComparison.Ordinal);
        Assert.Empty(bench.Disk.Links);
        Assert.Equal(scenario == "dossier connu" ? bench.Source : MoveBench.Documents, bench.Disk.KnownFolders[KnownFolderId.Documents]);
        await session.RollbackAsync(job.Id);
        bench.AssertOriginalsAt(bench.Source);
    }

    [Fact]
    public async Task M1_les_originaux_deja_absents_ne_sont_pas_comptes_comme_supprimes()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        File.Delete(bench.Disk.Host(bench.Source + @"\Sous\rapport.txt"));
        File.Delete(bench.Disk.Host(bench.Source + @"\vide.txt"));
        File.Delete(bench.Disk.Host(bench.Destination + @"\vide.txt"));
        var report = await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        Assert.Equal(2, report.ProcessedCount);
        Assert.Contains("2 original(aux) supprimé(s), 2 déjà absent(s)", report.Summary, StringComparison.Ordinal);
        Assert.Contains(report.Issues, i => i.Item == "vide.txt" && i.Reason.StartsWith("Absent des deux", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Issues, i => i.Item.EndsWith("rapport.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task M2_un_echec_n_affirme_rien_sur_les_originaux()
    {
        // L'original a disparu pendant la copie : dire « intacts » serait faux.
        using var bench = MoveBench.Create("fichier");
        var session = await StopAfterCopyAsync(bench);
        File.Delete(bench.Disk.Host(bench.Source));
        var report = await session.ResumeAsync((await session.OnlyJobAsync()).Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.DoesNotContain("intact", report.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("toujours là", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task M3_destination_renommee_pendant_la_suppression_des_originaux()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var renamed = MoveBench.Target + @"\Mes projets";
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal DeleteDone" && bench.Disk.Exists(bench.Destination))
            {
                Directory.Move(bench.Disk.Host(bench.Destination), bench.Disk.Host(renamed));
            }
        };
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("remettez-la", report.Summary, StringComparison.Ordinal);
        session.Faults.AfterEffect = null;

        // Deux issues : remettre le nom et reprendre, ou clore sans rien perdre.
        var open = await session.OnlyJobAsync();
        Assert.True(open.CanResume && open.CanClose);
        Directory.Move(bench.Disk.Host(renamed), bench.Disk.Host(bench.Destination));
        Assert.False((await session.OnlyJobAsync()).CanClose);
        Directory.Move(bench.Disk.Host(bench.Destination), bench.Disk.Host(renamed));
        var before = bench.Disk.AllFiles();
        await session.Service.CloseAsync((await session.Service.SimulateCloseAsync(job.Id, default)).Confirm(), default);
        Assert.Equal(before, bench.Disk.AllFiles());
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
    }

    [Theory]
    [InlineData(false, "relue sur le disque")]
    [InlineData(true, "mémoire de Windows")]
    public async Task M4_la_phrase_dit_comment_la_copie_a_ete_relue(bool onlyCache, string expected)
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        session.Files.OnlyCache = onlyCache;
        var report = await session.MoveAsync(bench.Request);
        Assert.Contains(expected, report.Verification.Message, StringComparison.Ordinal);
        Assert.Equal(onlyCache, !report.Verification.Message.Contains("relue sur le disque", StringComparison.Ordinal));
    }

    [Fact]
    public async Task M5_destination_chiffree_refusee()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        session.Files.Overrides[MoveBench.Target] = new() { Name = "", IsDirectory = true, IsEncrypted = true };
        var recap = (await session.Service.SimulateAsync(bench.Request, null, default)).Recap;
        Assert.Contains(recap.Blockers, b => b.Contains("chiffré", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"C:\Dropbox\Projets", null)]
    [InlineData(@"C:\Données\Mon Drive\Projets", null)]
    [InlineData(@"C:\Synchro\Projets", @"C:\Synchro\.dropbox.cache")]
    public async Task M6_autre_service_de_synchronisation_annonce(string source, string? marker)
    {
        using var bench = MoveBench.Create("dossier");
        bench.Disk.AddFile(source + @"\a.txt", "a");
        if (marker is not null)
        {
            bench.Disk.AddFolder(marker);
        }

        var session = bench.Start();
        var recap = (await session.Service.SimulateAsync(bench.Request with { SourcePath = source }, null, default)).Recap;
        Assert.True(recap.CanConfirm);
        Assert.Contains(recap.Warnings, w => w.Contains("autres appareils", StringComparison.Ordinal));
        Assert.DoesNotContain((await session.Service.SimulateAsync(bench.Request, null, default)).Recap.Warnings, w => w.Contains("autres appareils", StringComparison.Ordinal));
    }

    [Fact]
    public async Task M6_la_confirmation_rappelle_le_cas_des_sauvegardes_en_ligne()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var recap = (await session.Service.SimulateFinalizeAsync((await session.OnlyJobAsync()).Id, default)).Recap;
        Assert.Contains(recap.Lines, l => l.Value.Contains("Google Drive", StringComparison.Ordinal));
    }

    [Fact]
    public async Task M7_disque_systeme_plein_la_confirmation_reste_possible()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var id = (await session.OnlyJobAsync()).Id;
        var reserve = Path.Combine(bench.Disk.JournalDirectory, id.ToString("N") + ".reserve");
        Assert.True(new FileInfo(reserve).Length >= 64 * 1024);

        // Disque plein : écrire n'est possible qu'une fois la réserve rendue.
        bench.JournalDisk = () =>
        {
            if (File.Exists(reserve))
            {
                throw new IOException("Espace insuffisant.");
            }
        };
        var next = bench.Start();
        Assert.Equal(ActionOutcome.Succeeded, (await next.FinalizeAsync(id)).Outcome);
        bench.AssertCompleted();
        Assert.False(File.Exists(reserve));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M7_la_reserve_est_rendue_a_la_fin(bool back)
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var id = (await session.OnlyJobAsync()).Id;
        _ = back ? await session.RollbackAsync(id) : await session.FinalizeAsync(id);
        Assert.Empty(Directory.GetFiles(bench.Disk.JournalDirectory, "*.reserve"));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task M8_disque_source_debranche_pendant_la_copie(string scenario)
    {
        using var reference = MoveBench.Create(scenario);
        var counting = reference.Start();
        await counting.MoveAsync(reference.Request);
        foreach (var n in FaultSampling.Operations(counting.Faults.Log))
        {
            using var bench = MoveBench.Create(scenario);
            var volume = bench.Disk.Volumes['C'];
            var session = bench.Start();
            Unplug(session, bench, 'C', n, after: true);
            var report = await session.MoveAsync(bench.Request);
            Assert.DoesNotContain(report.Issues, i => i.Reason.StartsWith("Supprimé", StringComparison.Ordinal));
            bench.Disk.Volumes['C'] = volume;
            session.Faults.AfterEffect = null;
            foreach (var job in await session.Service.ListOpenJobsAsync(default))
            {
                if (job.CanResume)
                {
                    Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
                }
            }

            bench.AssertAwaiting(await session.OnlyJobAsync());
        }
    }

    [Fact]
    public async Task M9_une_reponse_absurde_devient_un_echec_explique()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        session.Faults.Before = (_, name) =>
        {
            if (name == "journal Verified")
            {
                throw new InvalidOperationException("Réponse incohérente du pilote.");
            }
        };
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        session.Faults.Before = (_, name) =>
        {
            if (name == "journal DeleteDone")
            {
                throw new InvalidOperationException("Réponse incohérente du pilote.");
            }
        };
        var id = (await session.OnlyJobAsync()).Id;
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(id)).Outcome);
        Assert.Equal(ActionOutcome.Failed, (await session.FinalizeAsync(id)).Outcome);
        session.Faults.Before = null;
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(id)).Outcome);
        bench.AssertCompleted();
    }

    // --- Protections qui ne tenaient qu'à un seul test.

    [Fact]
    public async Task Fragilite_la_destination_mene_au_meme_fichier_que_l_original()
    {
        // La copie a été remplacée par un lien vers l'original : les deux chemins montrent LE MÊME fichier.
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var id = (await session.OnlyJobAsync()).Id;
        Directory.Move(bench.Disk.Host(bench.Destination), bench.Disk.Host(MoveBench.Target + @"\Ailleurs"));
        bench.Disk.AddLink(bench.Destination, bench.Source);
        var simulation = await session.Service.SimulateFinalizeAsync(id, default);
        if (simulation.Recap.CanConfirm)
        {
            await session.Service.FinalizeAsync(simulation.Confirm(), null, default);
        }

        bench.AssertOriginalsAt(bench.Source);
    }

    [Fact]
    public void Fragilite_hardlink_entre_les_deux_emplacements()
    {
        // Même identité sous deux noms réels différents : supprimer l'un laisserait un seul exemplaire non vérifié.
        using var disk = new PortableDisk();
        disk.AddFile(@"C:\Données\a.txt", "x");
        disk.AddFile(@"D:\Perso\a.txt", "x");
        var files = new PortableMoveFileSystem(disk, new FaultInjector()) { SameIdentity = true };
        var outcome = PairedDeletion.Delete(
            files, _ => PcOptimizer.Core.Safety.GuardVerdict.Allow, @"C:\Données\a.txt", @"D:\Perso\a.txt", null, null, default);
        Assert.Equal(DeletionResult.Kept, outcome.Result);
        Assert.True(disk.Exists(@"C:\Données\a.txt"));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Fragilite_copie_videe_pendant_l_interruption_refaite_a_la_reprise(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        await StopAfterCopyAsync(bench);
        var next = bench.Start();
        var job = await next.OnlyJobAsync();
        var path = MoveNames.Partial(bench.Destination, job.Id) + @"\contenu" + Suffix(scenario);
        var date = File.GetLastWriteTimeUtc(bench.Disk.Host(path));

        // Ce que laisse un disque après une coupure : bonne taille, bonne date, contenu à zéro.
        bench.Disk.AddFile(path, new string('\0', System.Text.Encoding.UTF8.GetByteCount(bench.Disk.ReadText(path))), date);
        Assert.Equal(ActionOutcome.Succeeded, (await next.ResumeAsync(job.Id)).Outcome);
        bench.AssertAwaiting(await next.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Fragilite_original_et_copie_modifies_pareil_l_original_reste(string scenario)
    {
        // Les jumeaux sont d'accord entre eux mais plus avec le manifeste : ce n'est plus ce que l'utilisateur a confirmé.
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var original = (bench.Request.LeaveLink ? bench.Aside(job) : bench.Source) + Suffix(scenario);
        bench.Disk.AddFile(original, "autre version");
        bench.Disk.AddFile(bench.Destination + Suffix(scenario), "autre version");
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item == original && i.Reason.Contains("modifié", StringComparison.Ordinal));
        Assert.Equal("autre version", bench.Disk.ReadText(original));
    }

    private static string Suffix(string scenario) => scenario == "fichier" ? string.Empty : @"\Sous\rapport.txt";

    /// <summary>Panne ordinaire une fois toutes les copies validées : le déplacement reste ouvert, rien n'est nettoyé.</summary>
    private static async Task<MoveSession> StopAfterCopyAsync(MoveBench bench)
    {
        var session = bench.Start();
        session.Faults.Before = (_, name) =>
        {
            if (name == "journal Verified")
            {
                throw new IOException("Arrêt.");
            }
        };
        Assert.Equal(ActionOutcome.Failed, (await session.MoveAsync(bench.Request)).Outcome);
        session.Faults.Before = null;
        return session;
    }

    private static async Task CrashAfterAsync(MoveBench bench, string operation, string prefix = "")
    {
        var faults = new FaultInjector();
        faults.AfterEffect = (_, name) =>
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(operation, StringComparison.Ordinal))
            {
                faults.Kill();
            }
        };
        await Assert.ThrowsAsync<CrashException>(() => bench.Start(faults).MoveAsync(bench.Request));
    }

    private static void Unplug(MoveSession session, MoveBench bench, char drive, int operation, bool after)
    {
        void Remove(int n, string _)
        {
            if (n == operation)
            {
                bench.Disk.Volumes.Remove(drive);
            }
        }

        if (after)
        {
            session.Faults.AfterEffect = Remove;
        }
        else
        {
            session.Faults.Before = Remove;
        }
    }

    /// <summary>Disque débranché, « différent » ou « absent » ne veut plus rien dire : rien ne doit être noté sur un fichier.</summary>
    private static void AssertNoFalseFinding(MoveSession session, int unplugged) =>
        Assert.DoesNotContain(session.Faults.Log.Skip(unplugged), l => l is "journal CopyKept" or "journal OriginalKept");

    /// <summary>Disque absent à la fin : un succès complet n'est possible que si tout était déjà fait.</summary>
    private static void AssertHonest(ExecutionReport report, MoveBench bench, char drive)
    {
        if (report.Outcome == ActionOutcome.Failed)
        {
            return;
        }

        var left = bench.Disk.AllFiles().Keys.Where(f => f[0] == drive
            && (f.StartsWith(drive == 'D' ? bench.Destination : bench.Source, StringComparison.Ordinal) || f.Contains(".pcopt-", StringComparison.Ordinal))).ToList();
        Assert.True(left.Count == 0 || report.Issues.Count > 0, $"{report.Outcome} annoncé alors qu'il reste : {string.Join(", ", left)}");
    }
}
