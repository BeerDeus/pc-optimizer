using PcOptimizer.Core.Common;
using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Fin du déplacement : confirmation (les originaux partent) ou retour (les copies partent).</summary>
internal sealed partial class MoveEngine
{
    /// <summary>
    /// Supprime les originaux dont la copie est relue et identique. Une fois commencé, le retour en arrière n'est plus
    /// proposé : seule la suite l'est, car chaque original absent a sa copie vérifiée.
    /// </summary>
    public void FinalizeMove(CancellationToken cancellationToken)
    {
        if (State.Stage is not (MoveStage.AwaitingConfirmation or MoveStage.DeletingOriginals))
        {
            throw new MoveFailedException("Ce déplacement n'est pas en attente de confirmation.");
        }

        RequireVolumes();
        RepairPromotion();
        RequireCopy();
        if (UseKnownFolders(k => IsSwitchUndone(files, k, State)))
        {
            if (State.Stage == MoveStage.AwaitingConfirmation)
            {
                throw new MoveFailedException("La mise en service de la copie est à refaire : reprenez d'abord ce déplacement.");
            }

            Switch();
        }


        if (State.KnownFolderNew is { } expected
            && !WindowsPath.AreEqual(UseKnownFolders(k => k.GetPath(Plan.Request.KnownFolder!.Value)), expected))
        {
            throw new MoveFailedException("L'emplacement de ce dossier a changé depuis la copie : aucun original n'est supprimé.");
        }

        if (State.Stage == MoveStage.AwaitingConfirmation)
        {
            journal.Write(new(MoveEvent.DeletionStarted));
        }

        var originals = OriginalRoot();

        // Une suppression notée faite peut avoir été perdue dans une coupure : le fichier est revenu, il est retraité.
        var doomed = State.Files
            .Where(f => f.Status == JobFileStatus.Copied
                || (f.Status == JobFileStatus.OriginalDeleted && files.Find(At(originals, f)) is not null))
            .ToList();
        progress.Start("Vérification des copies, puis suppression des originaux", doomed.Sum(f => f.Size) * 2);
        foreach (var batch in Batches(doomed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.Write(new(MoveEvent.DeleteIntent) { Indexes = [.. batch.Select(f => f.Index)] });
            foreach (var file in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Item(file.RelativePath);
                var outcome = PairedDeletion.Delete(
                    files,
                    guard.CheckMoveSource,
                    victim: At(originals, file),
                    twin: At(State.DestinationPath, file),
                    file.Fingerprint ?? throw new MoveFailedException("Empreinte absente du journal."),
                    progress.Add,
                    cancellationToken);
                if (outcome.Result == DeletionResult.Kept)
                {
                    // Copie renommée ou supprimée en entier : inutile de conclure fichier par fichier.
                    RequireCopy();
                }

                Record(outcome, file, originals, State.DestinationPath, MoveEvent.DeleteDone, MoveEvent.OriginalKept);
            }
        }

        RemoveDirectories(originals, MoveEvent.DirectoriesDeleteIntent, guard.CheckMoveSource, "Laissé à l'ancien emplacement.");
        RemoveContainer();
        SealBothSides();
        RequireVolumes();
        journal.Write(new(MoveEvent.Completed));
    }

    /// <summary>
    /// Remet l'ancien emplacement en service, puis retire les copies identiques à leur original. Toute copie modifiée ou
    /// créée depuis est conservée et signalée.
    /// </summary>
    /// <param name="allowMissingDestination">
    /// Vrai si l'utilisateur l'a demandé lui-même : un disque de destination perdu ne doit pas l'empêcher de retrouver
    /// ses originaux. Les copies restent alors où elles sont.
    /// </param>
    /// <param name="cancellationToken">Arrêt entre deux fichiers ; le retour pourra être repris.</param>
    public void RollBack(bool allowMissingDestination, CancellationToken cancellationToken)
    {
        if (State.IsClosed || State.Stage is MoveStage.DeletingOriginals or MoveStage.Closing)
        {
            throw new MoveFailedException("Le retour en arrière n'est plus possible pour ce déplacement.");
        }

        RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
        var destinationPresent = IsVolumePresent(Plan.DestinationPath, Plan.DestinationVolumeSerial);
        if (!destinationPresent && !allowMissingDestination)
        {
            RequireVolume(Plan.DestinationPath, Plan.DestinationVolumeSerial, "de destination");
        }

        if (State.Stage != MoveStage.RollingBack)
        {
            // Avant d'écrire quoi que ce soit : une fois le retour commencé, la confirmation n'est plus proposée.
            RequireOriginals(destinationPresent);

            // Tranché une fois pour toutes, tant que le contenu temporaire est intact.
            var promoted = State.PromoteStarted
                && (destinationPresent
                    ? files.Find(State.PayloadPath) is null && files.Find(State.DestinationPath) is not null
                    : State.Stage is MoveStage.Promoted or MoveStage.AwaitingConfirmation);
            RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
            if (destinationPresent)
            {
                RequireVolumes();
            }

            journal.Write(new(MoveEvent.RollbackStarted) { Promoted = promoted });
        }

        if (destinationPresent)
        {
            RepairPromotion();
        }

        progress.Step("Remise en service de l'ancien emplacement");
        var originals = RestoreOriginalPlace();
        RestoreKnownFolder(originals, destinationPresent);
        if (!destinationPresent)
        {
            Note(State.RollbackOfPromoted ? State.DestinationPath : State.PartialPath,
                "Le disque de destination n'est pas branché : la copie qui s'y trouve n'a pas été retirée. Les fichiers créés ou modifiés depuis la copie ne sont que là : ne l'effacez pas.");
            SealBothSides();
            RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
            journal.Write(new(MoveEvent.RolledBack));
            return;
        }

        if (State.RollbackOfPromoted)
        {
            RemovePromotedCopies(originals, cancellationToken);
        }
        else
        {
            RemovePartialCopies(originals, cancellationToken);
        }

        RemoveContainer();
        SealBothSides();
        RequireVolumes();
        journal.Write(new(MoveEvent.RolledBack));
    }

    /// <summary>
    /// Clôture d'un déplacement sans issue : AUCUN fichier n'est supprimé. Si la destination est perdue, ce qui reste des
    /// originaux est remis en service. Une clôture commencée va toujours à son terme : tout échec est noté, pas bloquant.
    /// </summary>
    public void Close()
    {
        if (State.IsClosed)
        {
            throw new MoveFailedException("Ce déplacement est déjà terminé.");
        }

        if (State.Stage != MoveStage.Closing)
        {
            var isDestinationLost = !IsVolumePresent(Plan.DestinationPath, Plan.DestinationVolumeSerial)
                || files.Find(State.DestinationPath) is null;
            journal.Write(new(MoveEvent.ClosingStarted) { Restoring = isDestinationLost });
        }

        if (State.RestoreOnClose && IsVolumePresent(Plan.SourcePath, Plan.SourceVolumeSerial))
        {
            try
            {
                RestoreKnownFolder(RestoreOriginalPlace(), destinationPresent: false);
            }
            catch (Exception e) when (e is MoveIOException or MoveFailedException)
            {
                Note(Plan.SourcePath, "L'ancien emplacement n'a pas pu être remis en service : " + e.Message);
            }
        }

        SealBothSides();
        var onlyCopies = State.Files.Count(f => f.Status == JobFileStatus.OriginalDeleted);
        if (onlyCopies > 0)
        {
            Note(State.DestinationPath, $"{Format.Count(onlyCopies)} fichier(s) ne sont plus que sur ce disque : ne l'effacez pas. Leur copie avait été vérifiée avant de supprimer l'original.");
        }

        journal.Write(new(MoveEvent.Closed));
    }

    private void RequireCopy()
    {
        if (files.Find(State.DestinationPath) is null)
        {
            RequireVolumes();
            throw new MoveFailedException(
                $"La copie est introuvable à {State.DestinationPath}. Si vous l'avez renommée ou déplacée, remettez-la à cet endroit puis reprenez. Aucun original n'est supprimé sans elle.");
        }
    }

    /// <summary>
    /// Refuse de remettre en service un ancien emplacement nettement moins complet que la copie. Si la destination est
    /// perdue, ce qui reste des originaux vaut mieux que rien.
    /// </summary>
    private void RequireOriginals(bool destinationPresent)
    {
        if (State.KnownFolderNew is null && !State.OriginalRenameStarted)
        {
            return;
        }

        var root = CurrentOriginalRoot();
        var survey = OriginalsSurvey.Read(files, State, root);
        if (files.Find(root) is null || (destinationPresent && survey.IsMuchMissing))
        {
            RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
            throw new MoveFailedException(survey.Refusal);
        }
    }

    private string CurrentOriginalRoot() =>
        State.OriginalRenameStarted && files.Find(State.OriginalAsidePath) is not null ? State.OriginalAsidePath : Plan.SourcePath;

    private void RestoreKnownFolder(string originals, bool destinationPresent)
    {
        if (State.KnownFolderNew is not { } moved || State.KnownFolderPrevious is not { } previous)
        {
            return;
        }

        var id = Plan.Request.KnownFolder!.Value;
        var current = UseKnownFolders(k => k.GetPath(id));
        if (WindowsPath.AreEqual(current, previous))
        {
            return;
        }

        if (!WindowsPath.AreEqual(current, moved))
        {
            Note(current, "L'emplacement de ce dossier a été changé par ailleurs : il est laissé tel quel.");
            return;
        }

        var survey = OriginalsSurvey.Read(files, State, originals);
        RequireVolume(Plan.SourcePath, Plan.SourceVolumeSerial, "d'origine");
        if (files.Find(originals) is null || (destinationPresent && survey.IsMuchMissing))
        {
            // Sans leur jumeau, ces copies ne seront pas retirées : Windows doit continuer à les montrer.
            Note(moved, survey.Refusal);
            return;
        }

        journal.Write(new(MoveEvent.KnownFolderRestoreIntent) { Path = previous });
        SetKnownFolder(id, previous);
        journal.Write(new(MoveEvent.KnownFolderRestoreDone));
    }

    private void RemovePromotedCopies(string originals, CancellationToken cancellationToken)
    {
        var doomed = State.Files
            .Where(f => f.Status == JobFileStatus.Copied
                || (f.Status == JobFileStatus.CopyDeleted && files.Find(At(State.DestinationPath, f)) is not null))
            .ToList();
        progress.Start("Vérification des originaux, puis retrait de la copie", doomed.Sum(f => f.Size) * 2);
        foreach (var batch in Batches(doomed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.Write(new(MoveEvent.CopyDeleteIntent) { Indexes = [.. batch.Select(f => f.Index)] });
            foreach (var file in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Item(file.RelativePath);
                var outcome = PairedDeletion.Delete(
                    files,
                    guard.CheckMoveDestination,
                    victim: At(State.DestinationPath, file),
                    twin: At(originals, file),
                    expected: null,
                    progress.Add,
                    cancellationToken);
                Record(outcome, file, State.DestinationPath, originals, MoveEvent.CopyDeleteDone, MoveEvent.CopyKept);
            }
        }

        RemoveDirectories(
            State.DestinationPath, MoveEvent.CopyDirectoriesDeleteIntent, guard.CheckMoveDestination, "Conservé avec la copie.");
    }

    /// <summary>
    /// Copie sans nom final. Une copie validée suit la règle commune : elle ne part que si l'original, relu, est identique.
    /// Un fragment jamais validé ne part que si son original n'a pas bougé depuis le début.
    /// </summary>
    private void RemovePartialCopies(string originals, CancellationToken cancellationToken)
    {
        if (files.Find(State.PayloadPath) is null)
        {
            return;
        }

        var doomed = State.Files
            .Where(f => f.Status != JobFileStatus.CopyDeleted || files.Find(At(State.PayloadPath, f)) is not null)
            .ToList();
        progress.Start("Vérification des originaux, puis retrait de la copie", doomed.Where(f => f.Fingerprint is not null).Sum(f => f.Size) * 2);
        foreach (var batch in Batches(doomed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            journal.Write(new(MoveEvent.CopyDeleteIntent) { Indexes = [.. batch.Select(f => f.Index)] });
            foreach (var file in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress.Item(file.RelativePath);
                var victim = At(State.PayloadPath, file);
                var original = At(originals, file);
                var outcome = file.Fingerprint is null
                    ? RemoveFragment(file, victim, original)
                    : PairedDeletion.Delete(
                        files, guard.CheckMoveDestination, victim, original, expected: null, progress.Add, cancellationToken);
                Record(outcome, file, State.PayloadPath, originals, MoveEvent.CopyDeleteDone, MoveEvent.CopyKept);
            }
        }

        RemoveDirectories(
            State.PayloadPath, MoveEvent.CopyDirectoriesDeleteIntent, guard.CheckMoveDestination, "Conservé dans la copie incomplète.");
    }

    private DeletionOutcome RemoveFragment(JobFile file, string victim, string original)
    {
        try
        {
            if (files.Find(victim) is null)
            {
                return new(DeletionResult.AlreadyGone);
            }

            if (files.Find(original) is not { IsPlainFile: true } entry || entry.Size != file.Size || entry.LastWriteUtc != file.LastWriteUtc)
            {
                return DeletionOutcome.Kept("L'original a changé ou disparu : cet exemplaire, peut-être incomplet, est peut-être le dernier de sa version.");
            }

            DiscardFragment(victim);
            return new(DeletionResult.Deleted);
        }
        catch (MoveIOException e)
        {
            return DeletionOutcome.Kept(e.Message);
        }
    }

    /// <summary>
    /// Écrit le résultat, seulement si les deux disques sont là : débranché, un disque rend tout « absent », ce qui n'est
    /// un constat ni sur le fichier ni sur son jumeau.
    /// </summary>
    private void Record(DeletionOutcome outcome, JobFile file, string victimRoot, string twinRoot, MoveEvent done, MoveEvent kept)
    {
        RequireVolumes();
        switch (outcome.Result)
        {
            case DeletionResult.Kept:
                journal.Write(new(kept) { Index = file.Index, Issue = new(file.RelativePath, outcome.Reason ?? "Conservé.") });
                break;
            case DeletionResult.AlreadyGone:
                if (files.Find(At(victimRoot, file)) is not null)
                {
                    throw new MoveFailedException("Un disque a été débranché puis rebranché. Reprenez pour continuer.");
                }

                var isLostEverywhere = file.Fingerprint is not null && files.Find(At(twinRoot, file)) is null;
                RequireVolumes();
                journal.Write(new(done)
                {
                    Index = file.Index,
                    Absent = true,
                    Issue = isLostEverywhere
                        ? new(file.RelativePath, "Absent des deux emplacements : il a été supprimé en dehors de PC Optimizer.")
                        : null,
                });
                break;
            default:
                journal.Write(new(done) { Index = file.Index });
                break;
        }
    }

    /// <summary>Retire les dossiers du manifeste devenus vides, puis liste tout ce qui reste sans y toucher.</summary>
    private void RemoveDirectories(string root, MoveEvent intent, Func<string, GuardVerdict> check, string leftReason)
    {
        if (!Plan.IsDirectory || files.Find(root) is not { IsPlainDirectory: true })
        {
            return;
        }

        journal.Write(new(intent));
        for (var i = State.Directories.Count; i >= 0; i--)
        {
            var path = i == State.Directories.Count ? null : At(root, State.Directories[i]);
            if (path is not null)
            {
                TryDeleteDirectory(path, check);
            }
        }

        TryDeleteDirectory(root, check);
        if (files.Find(root) is not { IsPlainDirectory: true })
        {
            return;
        }

        try
        {
            var left = MoveTree.Scan(files, root, null, CancellationToken.None);
            var explained = State.Files.Where(f => f.KeptReason is not null).Select(f => f.RelativePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in left.Files.Select(f => f.RelativePath).Where(f => !explained.Contains(f)))
            {
                Note(At(root, item), leftReason + " Ce fichier ne faisait pas partie du déplacement.");
            }

            foreach (var item in left.Links)
            {
                Note(At(root, item), leftReason + " Les liens ne sont pas déplacés.");
            }

            foreach (var item in left.Obstacles)
            {
                Note(At(root, item.Item), leftReason);
            }

            if (left.Files.Count + left.Links.Count + left.Obstacles.Count == 0)
            {
                Note(root, "Des dossiers vides n'ont pas pu être retirés.");
            }
        }
        catch (MoveIOException e)
        {
            Note(root, "Ce qui reste dans ce dossier n'a pas pu être listé : " + e.Message);
        }
    }

    private void TryDeleteDirectory(string path, Func<string, GuardVerdict> check)
    {
        try
        {
            DeleteDirectory(path, check);
        }
        catch (MoveIOException e)
        {
            // Dossier ouvert dans une fenêtre, par exemple : vide ou non, il ne contient plus rien qui soit à nous.
            Note(path, "Ce dossier n'a pas pu être retiré : " + e.Message);
        }
    }
}
