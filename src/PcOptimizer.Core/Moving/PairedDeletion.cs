using PcOptimizer.Core.Safety;

namespace PcOptimizer.Core.Moving;

internal enum DeletionResult
{
    Deleted,

    /// <summary>Déjà absent : supprimé avant une interruption, ou par l'utilisateur.</summary>
    AlreadyGone,
    Kept,
}

internal sealed record DeletionOutcome(DeletionResult Result, string? Reason = null)
{
    public static DeletionOutcome Kept(string reason) => new(DeletionResult.Kept, reason);
}

/// <summary>
/// INVARIANT CENTRAL du déplacement : à tout instant, même après une coupure de courant à n'importe quelle instruction,
/// chaque fichier original existe intact à au moins un endroit connu du journal. Pour cela :
/// <list type="number">
/// <item>un fichier n'est supprimé que si son jumeau, à l'autre emplacement, vient d'être relu sur le disque et contient
/// exactement les mêmes octets, les deux fichiers étant tenus ouverts pendant toute l'opération ;</item>
/// <item>aucun fichier existant n'est écrasé ;</item>
/// <item>un fichier inconnu du manifeste n'est jamais supprimé.</item>
/// </list>
/// Cette classe est le SEUL endroit qui supprime un fichier dont le contenu a été validé, dans un sens (confirmation)
/// comme dans l'autre (retour, annulation). La seule autre suppression, <c>MoveEngine.DiscardFragment</c>, ne concerne que
/// le dossier temporaire du déplacement : un fragment jamais validé dont l'original n'a pas bougé, ou une copie à refaire
/// dont l'original, relu à l'instant, contient toujours tout ce qui avait été copié.
/// </summary>
internal static class PairedDeletion
{
    /// <param name="files">Accès aux fichiers.</param>
    /// <param name="check">Liste noire, appliquée au chemin réel du fichier à supprimer.</param>
    /// <param name="victim">Fichier à supprimer, sous sa forme réelle attendue.</param>
    /// <param name="twin">Jumeau qui doit subsister, sous sa forme réelle attendue.</param>
    /// <param name="expected">Empreinte du manifeste que le fichier à supprimer doit toujours avoir, si elle est exigée.</param>
    /// <param name="bytesRead">Progression.</param>
    /// <param name="cancellationToken">Arrêt avant la suppression, jamais pendant.</param>
    public static DeletionOutcome Delete(
        IMoveFileSystem files,
        Func<string, GuardVerdict> check,
        string victim,
        string twin,
        FileFingerprint? expected,
        Action<long>? bytesRead,
        CancellationToken cancellationToken)
    {
        if (WindowsPath.AreEqual(victim, twin))
        {
            return DeletionOutcome.Kept("Les deux emplacements désignent le même fichier.");
        }

        IPinnedItem doomed;
        try
        {
            doomed = files.Open(victim, PinMode.Delete);
        }
        catch (MoveIOException e) when (e.Kind == MoveErrorKind.NotFound)
        {
            return new(DeletionResult.AlreadyGone);
        }
        catch (MoveIOException e)
        {
            return DeletionOutcome.Kept(Describe(e));
        }

        using (doomed)
        {
            if (!doomed.Entry.IsPlainFile || !WindowsPath.AreEqual(doomed.FinalPath, victim))
            {
                return DeletionOutcome.Kept("L'élément a été remplacé par un autre.");
            }

            var verdict = check(doomed.FinalPath);
            if (!verdict.IsAllowed)
            {
                return DeletionOutcome.Kept(verdict.Message);
            }

            try
            {
                using var survivor = files.Open(twin, PinMode.ReadFromDisk);
                if (!survivor.Entry.IsPlainFile || !WindowsPath.AreEqual(survivor.FinalPath, twin))
                {
                    return DeletionOutcome.Kept("L'autre exemplaire a été remplacé par un autre élément.");
                }

                if (string.Equals(survivor.Identity, doomed.Identity, StringComparison.Ordinal))
                {
                    return DeletionOutcome.Kept("Les deux emplacements désignent le même fichier.");
                }

                if (survivor.Entry.Size != doomed.Entry.Size)
                {
                    return DeletionOutcome.Kept("Les deux exemplaires sont différents : l'un d'eux a été modifié.");
                }

                var doomedPrint = doomed.ComputeFingerprint(bytesRead, cancellationToken);
                if (expected is not null && !expected.Matches(doomedPrint))
                {
                    return DeletionOutcome.Kept("Le fichier d'origine a été modifié depuis la copie.");
                }

                if (!survivor.ComputeFingerprint(bytesRead, cancellationToken).Covers(doomedPrint))
                {
                    return DeletionOutcome.Kept("Les deux exemplaires sont différents : l'un d'eux a été modifié.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                doomed.Delete();

                // La suppression prend effet à la fermeture : elle a lieu pendant que le jumeau est encore tenu.
                doomed.Dispose();
                return new(DeletionResult.Deleted);
            }
            catch (MoveIOException e) when (e.Kind == MoveErrorKind.NotFound)
            {
                return DeletionOutcome.Kept("L'autre exemplaire n'existe plus : celui-ci est peut-être le dernier.");
            }
            catch (MoveIOException e)
            {
                return DeletionOutcome.Kept(Describe(e));
            }
        }
    }

    private static string Describe(MoveIOException e) => e.Kind switch
    {
        MoveErrorKind.InUse => "Le fichier est utilisé par un programme.",
        MoveErrorKind.AccessDenied => "Windows a refusé l'accès à ce fichier.",
        _ => e.Message,
    };
}
