using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Moving;

/// <summary>État des originaux d'après leur présence, leur taille et leur date. Les contenus ne sont pas relus ici.</summary>
internal sealed record OriginalsSurvey(int Total, int Missing, int Changed)
{
    /// <summary>
    /// L'emplacement des originaux n'existe plus, ou n'est qu'un lien : souvent NOTRE lien vers la copie, dont les fichiers
    /// ne doivent surtout pas être pris pour des originaux.
    /// </summary>
    public bool IsRootMissing { get; init; }

    /// <summary>
    /// Plus d'un original sur vingt manque : l'ancien emplacement est nettement moins complet que la copie, qui doit rester
    /// en service.
    /// </summary>
    public bool IsMuchMissing => Missing * 20 > Total;

    public string Refusal =>
        $"{Format.Count(Missing)} fichier(s) d'origine sur {Format.Count(Total)} manquent à l'ancien emplacement : la copie, plus complète, reste en service. Remettez-les en place, ou confirmez plutôt le déplacement.";

    /// <param name="files">Accès aux fichiers.</param>
    /// <param name="state">Manifeste.</param>
    /// <param name="root">Emplacement actuel des originaux.</param>
    public static OriginalsSurvey Read(IMoveFileSystem files, MoveJobState state, string root)
    {
        var place = files.Find(root);
        if (place is null or { IsLink: true })
        {
            var count = state.Files.Count(f => f.Status != JobFileStatus.Vanished);
            return new(count, count, 0) { IsRootMissing = true };
        }

        var (total, missing, changed) = (0, 0, 0);
        foreach (var file in state.Files.Where(f => f.Status != JobFileStatus.Vanished))
        {
            total++;
            var entry = files.Find(state.Plan.IsDirectory ? MoveNames.Join(root, file.RelativePath) : root);
            if (entry is not { IsPlainFile: true })
            {
                missing++;
            }
            else if (entry.Size != file.Size || entry.LastWriteUtc != file.LastWriteUtc)
            {
                changed++;
            }
        }

        return new(total, missing, changed);
    }
}

/// <summary>Travail fait au nouvel emplacement depuis sa mise en service, d'après la taille et la date des fichiers.</summary>
internal sealed record RecentWork(IReadOnlyList<string> Modified, IReadOnlyList<string> Added)
{
    public bool IsEmpty => Modified.Count + Added.Count == 0;

    /// <exception cref="MoveIOException">Inventaire impossible.</exception>
    public static RecentWork Read(IMoveFileSystem files, MoveJobState state, CancellationToken cancellationToken)
    {
        var known = state.Files
            .Where(f => f.Fingerprint is not null && f.Status != JobFileStatus.Vanished)
            .GroupBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            // Un fichier supprimé puis recréé pendant la copie a plusieurs entrées : la dernière décrit la copie actuelle.
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var modified = known.Values
            .Where(f =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = state.Plan.IsDirectory ? MoveNames.Join(state.DestinationPath, f.RelativePath) : state.DestinationPath;
                return files.Find(path) is { } entry && (entry.Size != f.Size || entry.LastWriteUtc != f.LastWriteUtc);
            })
            .Select(f => f.RelativePath)
            .ToList();
        if (!state.Plan.IsDirectory)
        {
            return new(modified, []);
        }

        var tree = MoveTree.Scan(files, state.DestinationPath, null, cancellationToken);
        return new(
            modified,
            [
                .. tree.Files.Select(f => f.RelativePath).Concat(tree.Links).Concat(tree.Obstacles.Select(o => o.Item))
                    .Where(f => !known.ContainsKey(f) && !state.SetAside.Contains(f)),
            ]);
    }
}
