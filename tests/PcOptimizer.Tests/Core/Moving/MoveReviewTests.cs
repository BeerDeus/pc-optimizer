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

    private static async Task CrashAfterAsync(MoveBench bench, string operation)
    {
        var faults = new FaultInjector();
        faults.AfterEffect = (_, name) =>
        {
            if (name == operation)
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
