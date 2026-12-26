using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

/// <summary>Bascule vers la copie, et son inverse.</summary>
internal sealed partial class MoveEngine
{
    private void Switch()
    {
        progress.Step("Bascule vers le nouvel emplacement");
        if (Plan.Request.Kind == MoveKind.KnownFolder)
        {
            SwitchKnownFolder(Plan.Request.KnownFolder ?? throw new MoveFailedException("Dossier Windows non précisé."));
        }
        else if (Plan.Request.LeaveLink)
        {
            SwitchLink();
        }
        else
        {
            RequireUnchanged();
        }
    }

    /// <summary>
    /// La bascule est notée faite, mais le disque dit le contraire : dernières écritures perdues dans une coupure de courant,
    /// ou lien retiré. La refaire est sans risque, chaque étape regarde d'abord ce qui existe.
    /// </summary>
    public static bool IsSwitchUndone(IMoveFileSystem files, IKnownFolderService knownFolders, MoveJobState state)
    {
        if (files.Find(state.DestinationPath) is null && files.Find(state.PayloadPath) is not null)
        {
            return true;
        }

        if (state.KnownFolderPrevious is { } previous && state.KnownFolderNew is { } moved)
        {
            var current = knownFolders.GetPath(state.Plan.Request.KnownFolder!.Value);
            return WindowsPath.AreEqual(current, previous) && !WindowsPath.AreEqual(current, moved);
        }

        if (!state.OriginalRenameStarted)
        {
            return false;
        }

        // Original revenu à sa place, ou mis de côté sans lien pour le remplacer.
        var source = files.Find(state.Plan.SourcePath);
        return files.Find(state.OriginalAsidePath) is null
            ? source is { IsPlainDirectory: true }
            : source is null || (source.IsPlainDirectory && files.List(state.Plan.SourcePath).Count == 0);
    }

    /// <summary>Vrai si la copie est déjà en service, donc peut-être déjà modifiée par l'utilisateur.</summary>
    private bool IsSwitched() => Plan.Request.Kind == MoveKind.KnownFolder
        ? State.KnownFolderNew is { } moved
            && WindowsPath.AreEqual(UseKnownFolders(k => k.GetPath(Plan.Request.KnownFolder!.Value)), moved)
        : Plan.Request.LeaveLink && files.Find(Plan.SourcePath) is { } entry && IsOurLink(entry);

    /// <summary>
    /// Après une longue interruption, l'original a pu évoluer : basculer montrerait une vieille version à l'utilisateur.
    /// </summary>
    private void RequireUnchanged()
    {
        if (!Compare(Plan.SourcePath, CancellationToken.None).IsEmpty)
        {
            throw new MoveFailedException(
                "Des fichiers d'origine ont changé depuis la copie. Annulez ce déplacement, puis recommencez : les copies différentes de leur original seront gardées.");
        }
    }

    private void SwitchKnownFolder(KnownFolderId id)
    {
        var current = UseKnownFolders(k => k.GetPath(id));
        if (State.KnownFolderNew is { } done && WindowsPath.AreEqual(current, done))
        {
            return;
        }

        if (!WindowsPath.AreEqual(current, State.KnownFolderPrevious ?? Plan.Request.SourcePath))
        {
            throw new MoveFailedException("L'emplacement de ce dossier a été changé par ailleurs. Annulez ce déplacement.");
        }

        RequireUnchanged();
        journal.Write(new(MoveEvent.KnownFolderIntent) { Previous = current, Path = State.DestinationPath });
        SetKnownFolder(id, State.DestinationPath);
        journal.Write(new(MoveEvent.KnownFolderDone));
    }

    private void SetKnownFolder(KnownFolderId id, string path)
    {
        var actual = UseKnownFolders(k =>
        {
            k.SetPath(id, path);
            return k.GetPath(id);
        });
        if (!WindowsPath.AreEqual(actual, path))
        {
            throw new MoveFailedException("Windows n'a pas enregistré le nouvel emplacement de ce dossier.");
        }
    }

    private void SwitchLink()
    {
        var aside = files.Find(State.OriginalAsidePath);
        if (aside is null)
        {
            if (files.Find(Plan.SourcePath) is not { IsPlainDirectory: true })
            {
                throw new MoveFailedException("Le dossier d'origine a été supprimé ou remplacé.");
            }

            RequireUnchanged();
            journal.Write(new(MoveEvent.OriginalRenameIntent) { Path = State.OriginalAsidePath });
            files.Rename(Plan.SourcePath, State.OriginalAsidePath);
            journal.Write(new(MoveEvent.OriginalRenameDone));
        }
        else if (!State.OriginalRenameStarted || !aside.IsPlainDirectory)
        {
            throw new MoveFailedException("Un autre élément occupe le nom prévu pour l'original : " + State.OriginalAsidePath);
        }

        try
        {
            CreateLink();
        }
        catch (Exception e) when (e is MoveIOException or MoveFailedException)
        {
            // Sans le lien, le dossier manquerait à l'utilisateur : l'original reprend sa place tout de suite.
            RestoreOriginalPlace();
            throw;
        }
    }

    private void CreateLink()
    {
        var existing = files.Find(Plan.SourcePath);
        if (existing is { IsLink: true } && IsOurLink(existing))
        {
            return;
        }

        if (existing is not null && !(existing.IsPlainDirectory && State.LinkStarted && files.List(Plan.SourcePath).Count == 0))
        {
            throw new MoveFailedException("Un nouvel élément a pris la place du dossier d'origine : " + Plan.SourcePath);
        }

        journal.Write(new(MoveEvent.LinkIntent) { Path = State.DestinationPath });
        if (existing is null)
        {
            files.CreateDirectory(Plan.SourcePath);
        }

        files.SetJunction(Plan.SourcePath, State.DestinationPath);
        if (files.Find(Plan.SourcePath) is not { } link || !IsOurLink(link))
        {
            throw new MoveFailedException("Le lien vers le nouvel emplacement n'a pas pu être vérifié.");
        }

        Seal(State.OriginalAsidePath + ".fin", deleteAfter: true);
        journal.Write(new(MoveEvent.LinkDone));
    }

    private bool IsOurLink(MoveEntry entry) =>
        entry is { IsLink: true, IsDirectory: true, LinkTarget: { } target } && State.LinkStarted
        && WindowsPath.TryNormalize(target, out var normalized) && WindowsPath.AreEqual(normalized, State.DestinationPath);

    /// <summary>Retire notre lien et redonne son nom à l'original. Sans effet si c'est déjà fait.</summary>
    /// <returns>Emplacement des originaux.</returns>
    private string RestoreOriginalPlace()
    {
        if (!State.OriginalRenameStarted)
        {
            return Plan.SourcePath;
        }

        if (files.Find(State.OriginalAsidePath) is null)
        {
            // Jamais renommé, ou déjà remis en place, éventuellement sous un autre nom.
            return State.OriginalRestorePath ?? Plan.SourcePath;
        }

        if (files.Find(Plan.SourcePath) is { } occupant && State.LinkStarted
            && (IsOurLink(occupant) || (occupant.IsPlainDirectory && files.List(Plan.SourcePath).Count == 0)))
        {
            journal.Write(new(MoveEvent.LinkRemoveIntent));
            using (var link = files.Open(Plan.SourcePath, PinMode.Delete))
            {
                // Un lien ou un dossier vide : aucun contenu ne peut disparaître, la cible n'est jamais suivie.
                if (!link.Entry.IsDirectory || !WindowsPath.AreEqual(link.FinalPath, Plan.SourcePath))
                {
                    throw new MoveFailedException("Le lien a été remplacé par un autre élément : " + Plan.SourcePath);
                }

                link.Delete();
            }

            journal.Write(new(MoveEvent.LinkRemoveDone));
        }

        const int attempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            var place = MoveNames.FirstFree(files, Plan.SourcePath, isDirectory: true);
            journal.Write(new(MoveEvent.OriginalRestoreIntent) { Path = place });
            try
            {
                files.Rename(State.OriginalAsidePath, place);
            }
            catch (MoveIOException e) when (e.Kind == MoveErrorKind.NameTaken && attempt < attempts)
            {
                continue;
            }

            if (!WindowsPath.AreEqual(place, Plan.SourcePath))
            {
                Note(place, "Un autre élément occupe l'ancien emplacement : votre dossier d'origine porte ce nom.");
            }

            journal.Write(new(MoveEvent.OriginalRestoreDone));
            return place;
        }
    }

    /// <summary>
    /// Emplacement des originaux une fois la bascule terminée. Avec un lien, jamais l'ancien chemin, même si le dossier
    /// mis de côté a déjà été retiré : l'ancien chemin mène alors à la copie.
    /// </summary>
    private string OriginalRoot() => Plan.Request.LeaveLink ? State.OriginalAsidePath : Plan.SourcePath;
}
