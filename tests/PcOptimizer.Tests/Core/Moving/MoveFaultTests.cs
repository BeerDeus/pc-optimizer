using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.History;
using PcOptimizer.Core.Moving;

namespace PcOptimizer.Tests.Core.Moving;

/// <summary>Pannes ordinaires : disque plein, verrou, corruption, annulation, changements faits par l'utilisateur.</summary>
public class MoveFaultTests
{
    public static TheoryData<string> Scenarios => ["dossier connu", "dossier", "dossier avec lien", "fichier"];

    public static TheoryData<string> Folders => ["dossier connu", "dossier", "dossier avec lien"];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Disque_plein_a_chaque_ecriture(string scenario)
    {
        var operations = FaultSampling.Operations(await LogAsync(scenario));
        foreach (var persistent in new[] { false, true })
        {
            foreach (var n in operations)
            {
                foreach (var back in new[] { false, true })
                {
                    using var bench = MoveBench.Create(scenario);
                    var session = bench.Start();
                    session.Faults.Before = (operation, name) =>
                    {
                        // Supprimer ou renommer ne demande pas de place : seules les vraies écritures échouent.
                        if ((operation == n || (persistent && operation > n)) && !name.StartsWith("suppression", StringComparison.Ordinal))
                        {
                            throw new MoveIOException(MoveErrorKind.DiskFull, name, "Le disque est plein.");
                        }
                    };
                    var report = await session.MoveAsync(bench.Request);
                    bench.AssertNothingLost();
                    if (report.Outcome is ActionOutcome.Succeeded or ActionOutcome.Partial)
                    {
                        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
                        bench.AssertNothingLost();
                    }

                    await RecoverAsync(bench, back);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Fichier_verrouille_pendant_la_copie_puis_reprise(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var locked = scenario == "fichier" ? bench.Source : bench.Source + @"\Sous\rapport.txt";
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        session.Files.Locked.Add(locked);
        var report = await session.Service.ExecuteAsync(simulation.Confirm(), null, default);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("n'a supprimé aucun", report.Summary, StringComparison.Ordinal);
        bench.AssertOriginalsAt(bench.Source);

        var job = await session.OnlyJobAsync();
        Assert.True(job.CanResume && job.CanRollBack && job.WasInterrupted);
        session.Files.Locked.Clear();
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Original_verrouille_a_la_confirmation_est_garde(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var root = bench.Request.LeaveLink ? bench.Aside(job) : bench.Source;
        var locked = scenario == "fichier" ? root : root + @"\Sous\rapport.txt";
        session.Files.Locked.Add(locked);
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Reason.Contains("utilisé", StringComparison.Ordinal));
        Assert.True(bench.Disk.Exists(locked));
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Copie_corrompue_une_fois_est_refaite(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var corrupted = 0;
        session.Files.CorruptCopy = _ => corrupted++ == 0;
        Assert.Equal(ActionOutcome.Succeeded, (await session.MoveAsync(bench.Request)).Outcome);
        Assert.True(corrupted > 1);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Copie_toujours_corrompue_echoue_proprement(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        session.Files.CorruptCopy = _ => true;
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("différente de l'original", report.Summary, StringComparison.Ordinal);
        Assert.False(bench.Disk.Exists(bench.Destination));
        bench.AssertOriginalsAt(bench.Source);
        await session.RollbackAsync((await session.OnlyJobAsync()).Id);
        bench.AssertRolledBack();
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Copie_deja_faite_puis_abimee_est_detectee_a_la_reprise(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var faults = new FaultInjector();
        faults.Before = (_, name) =>
        {
            if (name == "journal Verified")
            {
                throw new IOException("Panne avant la mise en place.");
            }
        };
        var session = bench.Start(faults);
        Assert.Equal(ActionOutcome.Failed, (await session.MoveAsync(bench.Request)).Outcome);
        var job = await session.OnlyJobAsync();
        var partial = MoveNames.Partial(bench.Destination, job.Id) + @"\contenu" + (scenario == "fichier" ? "" : @"\Sous\rapport.txt");
        var text = bench.Disk.ReadText(partial);
        bench.Disk.AddFile(partial, '#' + text[1..]);

        var next = bench.Start();
        Assert.Equal(ActionOutcome.Succeeded, (await next.ResumeAsync(job.Id)).Outcome);
        bench.AssertAwaiting(await next.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Copie_corrompue_ou_modifiee_apres_la_bascule_garde_l_original(string scenario)
    {
        // Même taille, même date : seule la relecture du contenu peut le voir.
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var suffix = scenario == "fichier" ? "" : @"\Sous\rapport.txt";
        var original = bench.Disk.ReadText(bench.Destination + suffix);
        bench.Disk.AddFile(bench.Destination + suffix, '#' + original[1..]);

        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Single(report.Issues, i => i.Reason.Contains("différents", StringComparison.Ordinal));
        bench.AssertNothingLost();
        Assert.True(bench.Disk.Exists((bench.Request.LeaveLink ? bench.Aside(job) : bench.Source) + suffix));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Original_modifie_avant_confirmation_est_garde(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var changed = (bench.Request.LeaveLink ? bench.Aside(job) : bench.Source) + (scenario == "fichier" ? "" : @"\Sous\rapport.txt");
        bench.Disk.AddFile(changed, "nouvelle version");
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Equal("nouvelle version", bench.Disk.ReadText(changed));
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Retour_garde_les_copies_modifiees_et_les_fichiers_crees_depuis(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var changed = bench.Destination + (scenario == "fichier" ? "" : @"\Sous\rapport.txt");
        bench.Disk.AddFile(changed, "travail d'aujourd'hui");
        if (scenario != "fichier")
        {
            bench.Disk.AddFile(bench.Destination + @"\Sous\nouveau.txt", "créé depuis");
        }

        var report = await session.RollbackAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Equal("travail d'aujourd'hui", bench.Disk.ReadText(changed));
        bench.AssertOriginalsAt(bench.Source);
        Assert.Empty(bench.Disk.Links);
        if (scenario != "fichier")
        {
            Assert.Equal("créé depuis", bench.Disk.ReadText(bench.Destination + @"\Sous\nouveau.txt"));
            Assert.Contains(report.Issues, i => i.Item.EndsWith("nouveau.txt", StringComparison.Ordinal));
            Assert.False(bench.Disk.Exists(bench.Destination + @"\lettre été.txt"));
        }

        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Annulation_a_chaque_ecriture(string scenario)
    {
        using var reference = MoveBench.Create(scenario);
        var counting = reference.Start();
        await counting.MoveAsync(reference.Request);
        foreach (var n in FaultSampling.Operations(counting.Faults.Log))
        {
            using var bench = MoveBench.Create(scenario);
            using var cancellation = new CancellationTokenSource();
            var session = bench.Start();
            session.Faults.Before = (operation, _) =>
            {
                if (operation == n)
                {
                    cancellation.Cancel();
                }
            };
            var report = await session.MoveAsync(bench.Request, cancellation.Token);
            var jobs = await session.Service.ListOpenJobsAsync(default);
            if (report.Outcome == ActionOutcome.Cancelled)
            {
                Assert.Empty(jobs);
                bench.AssertRolledBack();
            }
            else
            {
                // Annulé pendant la bascule, trop brève pour être coupée : elle va au bout et reste réversible.
                Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
                bench.AssertAwaiting(Assert.Single(jobs));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Confirmation_annulee_a_chaque_ecriture_puis_reprise(string scenario)
    {
        using var reference = MoveBench.Create(scenario);
        var counting = reference.Start();
        await counting.MoveAsync(reference.Request);
        var first = counting.Faults.Count + 1;
        await counting.FinalizeAsync((await counting.OnlyJobAsync()).Id);
        foreach (var n in FaultSampling.Operations(counting.Faults.Log, first))
        {
            using var bench = MoveBench.Create(scenario);
            using var cancellation = new CancellationTokenSource();
            var session = bench.Start();
            await session.MoveAsync(bench.Request);
            var job = await session.OnlyJobAsync();
            session.Faults.Before = (operation, _) =>
            {
                if (operation == n)
                {
                    cancellation.Cancel();
                }
            };
            var report = await session.FinalizeAsync(job.Id, cancellation.Token);
            bench.AssertNothingLost();
            if (report.Outcome == ActionOutcome.Cancelled)
            {
                job = await session.OnlyJobAsync();
                Assert.Equal(MoveStage.DeletingOriginals, job.Stage);
                Assert.False(job.CanRollBack);
                Assert.True(job.CanResume);
                Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
            }

            bench.AssertCompleted();
        }
    }

    [Fact]
    public async Task Acces_refuse_pendant_la_copie()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        session.Files.Denied.Add(bench.Source + @"\Sous\rapport.txt");
        Assert.Equal(ActionOutcome.Failed, (await session.Service.ExecuteAsync(simulation.Confirm(), null, default)).Outcome);
        bench.AssertOriginalsAt(bench.Source);
        await RecoverAsync(bench, back: true);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Source_modifiee_une_fois_pendant_la_copie(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var relative = scenario == "fichier" ? "" : @"Sous\rapport.txt";
        var done = false;
        session.Faults.AfterEffect = (_, name) =>
        {
            if (!done && name.StartsWith("copie", StringComparison.Ordinal) && (relative.Length == 0 || name.EndsWith(relative, StringComparison.Ordinal)))
            {
                done = true;
                Update(bench, relative, "version plus récente");
            }
        };
        Assert.Equal(ActionOutcome.Succeeded, (await session.MoveAsync(bench.Request)).Outcome);
        Assert.True(done);

        // Vu dès la copie, avant même d'être noté « fait » : la relecture finale n'est qu'un second filet.
        Assert.DoesNotContain("journal CopyDiscardIntent", session.Faults.Log);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Source_modifiee_juste_apres_sa_relecture(string scenario)
    {
        // Les empreintes concordent encore : seules la taille et la date trahissent le changement.
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var relative = scenario == "fichier" ? "" : @"Sous\rapport.txt";
        var source = relative.Length == 0 ? bench.Source : bench.Source + '\\' + relative;
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        var done = false;
        session.Files.AfterFingerprint = path =>
        {
            if (!done && path == source)
            {
                done = true;
                Update(bench, relative, "version plus récente");
            }
        };
        var before = bench.Originals[relative];
        var report = await session.Service.ExecuteAsync(simulation.Confirm(), null, default);
        Assert.True(done);
        Assert.DoesNotContain("journal CopyDiscardIntent", session.Faults.Log);

        // La première copie était fidèle et complète : elle est gardée sous un autre nom, et le compte rendu le dit.
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Single(report.Issues, i => i.Reason.Contains("copie précédente", StringComparison.Ordinal));
        Assert.Contains(bench.Disk.AllFiles(), f => f.Key.StartsWith(@"D:\", StringComparison.Ordinal) && f.Value == before);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Source_modifiee_sans_arret_echoue_proprement(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var relative = scenario == "fichier" ? "" : @"Sous\rapport.txt";
        var version = 0;
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name.StartsWith("copie", StringComparison.Ordinal) && (relative.Length == 0 || name.EndsWith(relative, StringComparison.Ordinal)))
            {
                version++;
                Update(bench, relative, "version " + version, version);
            }
        };
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("en permanence", report.Summary, StringComparison.Ordinal);
        session.Faults.AfterEffect = null;
        bench.AssertOriginalsAt(bench.Source);
        await RecoverAsync(bench, back: false);
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public async Task Fichier_ajoute_modifie_ou_supprime_avant_la_bascule(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var copies = 0;
        session.Faults.AfterEffect = (_, name) =>
        {
            // Après la dernière copie prévue (4 fichiers).
            if (name.StartsWith("journal CopyDone", StringComparison.Ordinal) && ++copies == 4)
            {
                bench.Original(@"Tout nouveau\Sous-dossier\ajout.txt", "ajouté pendant la copie");
                Update(bench, "lettre été.txt", "relue et corrigée");
                File.Delete(bench.Disk.Host(bench.Source + @"\Sous\rapport.txt"));
            }
        };
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Single(report.Issues, i => i.Item == @"Sous\rapport.txt");
        bench.AssertNothingLost();
        bench.AssertOriginalsAt(bench.Destination);
        var final = await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertNothingLost();
        bench.AssertOriginalsAt(bench.Destination);
        Assert.NotEqual(ActionOutcome.Failed, final.Outcome);
    }

    [Fact]
    public async Task Fichier_supprime_avant_sa_copie()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        var ephemeral = bench.Disk.AddFile(bench.Source + @"\zzz temporaire.tmp", "x");
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal CopyIntent" && bench.Disk.Exists(ephemeral))
            {
                File.Delete(bench.Disk.Host(ephemeral));
            }
        };
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item == "zzz temporaire.tmp");
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Original_disparu_pendant_l_interruption_la_copie_n_est_jamais_retiree()
    {
        // L'utilisateur croit le déplacement terminé et supprime l'original, puis demande l'annulation.
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start(new FaultInjector { CrashAt = await IndexOfAsync("dossier", "journal Verified"), Kind = CrashKind.After });
        await Assert.ThrowsAsync<CrashException>(() => session.MoveAsync(bench.Request));
        Directory.Delete(bench.Disk.Host(bench.Source), recursive: true);
        bench.AssertNothingLost();

        var next = bench.Start();
        var job = await next.OnlyJobAsync();
        Assert.Equal(ActionOutcome.Failed, (await next.ResumeAsync(job.Id)).Outcome);
        bench.AssertNothingLost();
        var report = await next.RollbackAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Reason.Contains("dernier", StringComparison.Ordinal));
        bench.AssertNothingLost();
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Originaux_supprimes_par_l_utilisateur_avant_le_retour(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var simulation = await session.Service.SimulateRollbackAsync(job.Id, default);
        var root = bench.Disk.Host(bench.Request.LeaveLink ? bench.Aside(job) : bench.Source);
        if (scenario == "fichier")
        {
            File.Delete(root);
        }
        else
        {
            Directory.Delete(root, recursive: true);
        }

        await session.Service.RollbackAsync(simulation.Confirm(), null, default);
        bench.AssertNothingLost();
        bench.AssertOriginalsAt(bench.Destination);
        Assert.False((await session.Service.SimulateRollbackAsync(job.Id, default)).Recap.CanConfirm);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Nom_pris_au_dernier_moment(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        var taken = bench.Destination;
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal PromoteIntent" && !bench.Disk.Exists(taken))
            {
                bench.Stranger(taken + (scenario == "fichier" ? "" : @"\Sous\rapport.txt"), "chiffres");
            }
        };
        bench.Destination = MoveNames.Join(MoveBench.Target, MoveNames.Numbered(MoveNames.Leaf(taken), 2, scenario != "fichier"));
        var report = await session.MoveAsync(bench.Request);
        Assert.Contains(report.Issues, i => i.Item == bench.Destination);
        var job = await session.OnlyJobAsync();
        Assert.Equal(bench.Destination, job.CurrentDestinationPath);
        bench.AssertAwaiting(job);
        await session.FinalizeAsync(job.Id);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Nom_pris_puis_coupure_puis_retour_ne_touche_pas_l_etranger()
    {
        // Le contenu étranger est identique à une copie : seule la règle « inconnu = intouchable » le protège.
        var crash = await IndexOfAsync("dossier", "journal PromoteIntent");
        using var bench = MoveBench.Create("dossier");
        await Assert.ThrowsAsync<CrashException>(() =>
            bench.Start(new FaultInjector { CrashAt = crash, Kind = CrashKind.After }).MoveAsync(bench.Request));
        bench.Stranger(bench.Destination + @"\Sous\rapport.txt", "chiffres");
        for (var second = 1; ; second++)
        {
            if ((await bench.Start().Service.ListOpenJobsAsync(default)).Count == 0)
            {
                break;
            }

            var session = bench.Start(new FaultInjector { CrashAt = second, Kind = CrashKind.After });
            try
            {
                await session.RollbackAsync((await session.OnlyJobAsync()).Id);
                break;
            }
            catch (CrashException)
            {
                bench.AssertNothingLost();
            }
        }

        bench.AssertOriginalsAt(bench.Source);
        bench.AssertNoTemporary();
    }

    [Fact]
    public async Task Renommage_perdu_par_le_disque_apres_coupure()
    {
        // Le journal dit « nom final donné », mais le disque cible a perdu ce renommage dans la coupure.
        using var bench = MoveBench.Create("dossier avec lien");
        var crash = await IndexOfAsync("dossier avec lien", "journal PromoteDone");
        await Assert.ThrowsAsync<CrashException>(() =>
            bench.Start(new FaultInjector { CrashAt = crash, Kind = CrashKind.After }).MoveAsync(bench.Request));
        var session = bench.Start();
        var job = await session.OnlyJobAsync();
        Directory.Move(bench.Disk.Host(bench.Destination), Path.Combine(bench.Disk.Host(MoveNames.Partial(bench.Destination, job.Id)), "contenu"));
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        bench.AssertAwaiting(await session.OnlyJobAsync());
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Disque_cible_debranche_a_chaque_ecriture(string scenario)
    {
        foreach (var n in FaultSampling.Operations(await LogAsync(scenario)))
        {
            using var bench = MoveBench.Create(scenario);
            var volume = bench.Disk.Volumes['D'];
            var session = bench.Start();
            session.Faults.Before = (operation, _) =>
            {
                if (operation == n)
                {
                    bench.Disk.Volumes.Remove('D');
                }
            };
            var report = await session.MoveAsync(bench.Request);
            if (report.Outcome == ActionOutcome.Succeeded && bench.Disk.Volumes.ContainsKey('D'))
            {
                await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
            }

            session.Faults.Before = null;
            bench.AssertNothingLost();
            foreach (var job in await session.Service.ListOpenJobsAsync(default))
            {
                // Un autre disque sur la même lettre n'est pas le nôtre.
                bench.Disk.Volumes['D'] = volume with { Serial = "FFFF-FFFF" };
                Assert.False((await session.Service.SimulateFinalizeAsync(job.Id, default)).Recap.CanConfirm);
                if (job.CanResume)
                {
                    Assert.Equal(ActionOutcome.Failed, (await session.ResumeAsync(job.Id)).Outcome);
                }
            }

            bench.Disk.Volumes['D'] = volume;
            await RecoverAsync(bench, back: n % 2 == 0);
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Disque_cible_debranche_pendant_la_confirmation_ne_la_termine_pas(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var volume = bench.Disk.Volumes['D'];
        session.Faults.AfterEffect = (_, name) =>
        {
            if (name == "journal DeleteIntent")
            {
                bench.Disk.Volumes.Remove('D');
            }
        };
        var report = await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Equal(0, report.ProcessedCount);
        var job = await session.OnlyJobAsync();
        Assert.Equal(MoveStage.DeletingOriginals, job.Stage);
        session.Faults.AfterEffect = null;
        bench.Disk.Volumes['D'] = volume;
        Assert.Equal(ActionOutcome.Succeeded, (await session.ResumeAsync(job.Id)).Outcome);
        bench.AssertCompleted();
    }

    [Fact]
    public async Task Informations_cachees_sur_un_dossier_le_dossier_reste()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        var folder = bench.Source + @"\Sous";
        session.Files.Accesses[folder] = new() { AlternateStreamBytes = 12 };
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("cachées", StringComparison.Ordinal));
        await session.Service.ExecuteAsync(simulation.Confirm(), null, default);
        var report = await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.True(bench.Disk.Exists(folder));
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Fact]
    public async Task Taille_perimee_dans_la_liste_du_dossier_sans_effet()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        session.Files.StaleListing.Add(bench.Source + @"\Sous\rapport.txt");
        Assert.Equal(ActionOutcome.Succeeded, (await session.MoveAsync(bench.Request)).Outcome);
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        bench.AssertCompleted();
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Retour_possible_meme_si_le_disque_cible_est_perdu(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        bench.Disk.Volumes.Remove('D');
        var simulation = await session.Service.SimulateRollbackAsync(job.Id, default);
        Assert.Contains(simulation.Recap.Warnings, w => w.Contains("pas branché", StringComparison.Ordinal));
        var report = await session.Service.RollbackAsync(simulation.Confirm(), null, default);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        bench.AssertOriginalsAt(bench.Source);
        bench.AssertOriginalsAt(bench.Destination);
        Assert.Empty(bench.Disk.Links);
        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public async Task Fichiers_et_liens_inconnus_restent_apres_confirmation(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        if (!bench.Request.LeaveLink)
        {
            bench.Disk.AddLink(bench.Source + @"\Sous\Lien", @"C:\Données");
        }

        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var root = bench.Request.LeaveLink ? bench.Aside(job) : bench.Source;
        bench.Stranger(root + @"\Sous\arrivé après.txt", "nouveau");
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Partial, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item.EndsWith("arrivé après.txt", StringComparison.Ordinal));
        bench.AssertNothingLost();
        bench.AssertOriginalsAt(bench.Destination);
        Assert.False(bench.Disk.Exists(root + @"\lettre été.txt"));
        if (!bench.Request.LeaveLink)
        {
            Assert.True(bench.Disk.Links.ContainsKey(bench.Source + @"\Sous\Lien"));
            Assert.Contains(report.Issues, i => i.Item.EndsWith("Lien", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Ancien_emplacement_repris_par_l_utilisateur_pendant_un_retour()
    {
        using var bench = MoveBench.Create("dossier avec lien");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        bench.Disk.Links.Remove(bench.Source);
        bench.Stranger(bench.Source + @"\Sous\rapport.txt", "autre chose");
        var report = await session.RollbackAsync((await session.OnlyJobAsync()).Id);
        Assert.Contains(report.Issues, i => i.Item == bench.Source + " (2)");
        bench.AssertOriginalsAt(bench.Source + " (2)");
        Assert.Equal("autre chose", bench.Disk.ReadText(bench.Source + @"\Sous\rapport.txt"));
    }

    [Fact]
    public async Task Windows_refuse_le_nouvel_emplacement()
    {
        using var bench = MoveBench.Create("dossier connu");
        var session = bench.Start();
        session.KnownFolders.Refuse = true;
        Assert.Equal(ActionOutcome.Failed, (await session.MoveAsync(bench.Request)).Outcome);
        Assert.Equal(bench.Source, bench.Disk.KnownFolders[KnownFolderId.Documents]);
        await RecoverAsync(bench, back: true);
    }

    [Fact]
    public async Task Dossier_connu_change_ailleurs_bloque_la_confirmation()
    {
        using var bench = MoveBench.Create("dossier connu");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        bench.Disk.KnownFolders[KnownFolderId.Documents] = @"C:\Données";
        var report = await session.FinalizeAsync(job.Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        bench.AssertOriginalsAt(bench.Source);
        bench.AssertOriginalsAt(bench.Destination);
    }

    [Fact]
    public async Task Source_modifiee_entre_la_mise_en_place_et_la_reprise()
    {
        using var bench = MoveBench.Create("dossier connu");
        var crash = await IndexOfAsync("dossier connu", "journal PromoteDone");
        await Assert.ThrowsAsync<CrashException>(() =>
            bench.Start(new FaultInjector { CrashAt = crash, Kind = CrashKind.After }).MoveAsync(bench.Request));
        Update(bench, "lettre été.txt", "écrite après la coupure");
        var session = bench.Start();
        var job = await session.OnlyJobAsync();
        var report = await session.ResumeAsync(job.Id);
        Assert.Equal(ActionOutcome.Failed, report.Outcome);
        Assert.Contains("changé", report.Summary, StringComparison.Ordinal);
        await session.RollbackAsync(job.Id);
        bench.AssertNothingLost();
        bench.AssertOriginalsAt(bench.Source);
        Assert.Equal(bench.Source, bench.Disk.KnownFolders[KnownFolderId.Documents]);
    }

    [Theory]
    [InlineData(HealthState.Unhealthy, HealthState.Healthy)]
    [InlineData(HealthState.Healthy, HealthState.Unhealthy)]
    public async Task Disque_devenu_defaillant_bloque_la_suppression(HealthState source, HealthState target)
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var confirmed = (await session.Service.SimulateFinalizeAsync(job.Id, default)).Confirm();
        bench.Storage.SourceDisk = bench.Storage.SourceDisk with { Health = new() { State = source } };
        bench.Storage.TargetDisk = bench.Storage.TargetDisk with { Health = new() { State = target } };
        Assert.False((await session.Service.SimulateFinalizeAsync(job.Id, default)).Recap.CanConfirm);
        Assert.Equal(ActionOutcome.Failed, (await session.Service.FinalizeAsync(confirmed, null, default)).Outcome);
        bench.AssertAwaiting(job);
        Assert.Equal(source != HealthState.Unhealthy, (await session.Service.SimulateRollbackAsync(job.Id, default)).Recap.CanConfirm);
    }

    [Fact]
    public async Task Historique_du_deplacement_et_de_son_annulation()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var job = await session.OnlyJobAsync();
        var entry = Assert.Single(bench.History.Entries);
        Assert.Equal(HistoryKind.Move, entry.Kind);
        Assert.Equal(new(UndoKind.MoveRollback, job.Id.ToString()), entry.Undo);
        await session.RollbackAsync(job.Id);
        Assert.Equal(HistoryKind.MoveRolledBack, bench.History.Entries[0].Kind);
        Assert.NotNull(bench.History.Entries[1].UndoneAt);
    }

    [Fact]
    public async Task Historique_en_panne_signale_sans_faire_echouer()
    {
        using var bench = MoveBench.Create("dossier");
        bench.History.Broken = true;
        var session = bench.Start();
        var report = await session.MoveAsync(bench.Request);
        Assert.Equal(ActionOutcome.Succeeded, report.Outcome);
        Assert.Contains(report.Issues, i => i.Item == "Historique");
    }

    [Fact]
    public async Task Avancement_croissant_et_messages_presents()
    {
        using var bench = MoveBench.Create("dossier");
        var session = bench.Start();
        var seen = new List<PcOptimizer.Core.Common.OperationProgress>();
        var simulation = await session.Service.SimulateAsync(bench.Request, null, default);
        await session.Service.ExecuteAsync(simulation.Confirm(), new Recorder(seen), default);
        Assert.NotEmpty(seen);
        Assert.All(seen, p => Assert.True(p.Message.Length > 0 && p.Fraction is null or (>= 0 and <= 1)));
    }

    private sealed class Recorder(List<PcOptimizer.Core.Common.OperationProgress> seen) : IProgress<PcOptimizer.Core.Common.OperationProgress>
    {
        public void Report(PcOptimizer.Core.Common.OperationProgress value) => seen.Add(value);
    }

    private static void Update(MoveBench bench, string relative, string content, int minutes = 1)
    {
        var path = bench.Original(relative, content);
        File.SetLastWriteTimeUtc(bench.Disk.Host(path), new DateTime(2025, 1, 2, 3, minutes, 0, DateTimeKind.Utc));
    }

    private static async Task<IReadOnlyList<string>> LogAsync(string scenario)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        await session.FinalizeAsync((await session.OnlyJobAsync()).Id);
        return session.Faults.Log;
    }

    /// <summary>Numéro de la première écriture de ce nom dans un déplacement sans incident.</summary>
    private static async Task<int> IndexOfAsync(string scenario, string name)
    {
        using var bench = MoveBench.Create(scenario);
        var session = bench.Start();
        await session.MoveAsync(bench.Request);
        var index = session.Faults.Log.IndexOf(name);
        Assert.True(index >= 0, string.Join('\n', session.Faults.Log));
        return index + 1;
    }

    /// <summary>
    /// Après une panne, le déplacement peut toujours être mené à son terme ou annulé. Des restes vides ou signalés sont
    /// admis, une perte jamais.
    /// </summary>
    private static async Task RecoverAsync(MoveBench bench, bool back)
    {
        var session = bench.Start();
        for (var round = 0; round < 3; round++)
        {
            var jobs = await session.Service.ListOpenJobsAsync(default);
            if (jobs.Count == 0)
            {
                break;
            }

            var job = Assert.Single(jobs);
            var report = back && job.CanRollBack
                ? await session.RollbackAsync(job.Id)
                : job.Stage == MoveStage.AwaitingConfirmation ? await session.FinalizeAsync(job.Id) : await session.ResumeAsync(job.Id);
            Assert.True(report.Outcome is ActionOutcome.Succeeded or ActionOutcome.Partial, report.Summary);
            bench.AssertNothingLost();
        }

        Assert.Empty(await session.Service.ListOpenJobsAsync(default));
        if (bench.Disk.Exists(bench.Destination))
        {
            bench.AssertOriginalsAt(bench.Destination);
        }
        else
        {
            bench.AssertOriginalsAt(bench.Source);
        }
    }
}
