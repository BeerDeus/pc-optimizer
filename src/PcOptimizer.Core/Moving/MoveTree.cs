using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Moving;

/// <summary>Contenu complet d'un dossier, liens listés mais jamais suivis.</summary>
internal sealed class MoveTree
{
    public List<ManifestFile> Files { get; } = [];

    /// <summary>Parents avant enfants.</summary>
    public List<string> Directories { get; } = [];

    public List<string> Links { get; } = [];

    /// <summary>Éléments qui empêchent un déplacement fidèle.</summary>
    public List<ActionIssue> Obstacles { get; } = [];

    /// <exception cref="MoveIOException">Un dossier est illisible : un inventaire partiel ne vaut rien.</exception>
    public static MoveTree Scan(
        IMoveFileSystem files, string root, Action<string>? visiting, CancellationToken cancellationToken)
    {
        var tree = new MoveTree();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>([string.Empty]);
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            visiting?.Invoke(directory);
            if (directory.Length > 0)
            {
                tree.Directories.Add(directory);
            }

            foreach (var entry in files.List(directory.Length == 0 ? root : MoveNames.Join(root, directory)))
            {
                var relative = directory.Length == 0 ? entry.Name : MoveNames.Join(directory, entry.Name);
                if (Obstacle(entry) is { } reason)
                {
                    tree.Obstacles.Add(new(relative, reason));
                }
                else if (!names.Add(relative))
                {
                    tree.Obstacles.Add(new(relative, "Deux éléments ne diffèrent que par les majuscules : le disque cible les confondrait."));
                }
                else if (entry.IsLink)
                {
                    tree.Links.Add(relative);
                }
                else if (entry.IsDirectory)
                {
                    pending.Push(relative);
                }
                else
                {
                    tree.Files.Add(new(relative, entry.Size, entry.LastWriteUtc));
                }
            }
        }

        return tree;
    }

    public static string? Obstacle(MoveEntry entry)
    {
        if (!MoveNames.IsSupported(entry.Name))
        {
            return "Ce nom n'est pas valide sous Windows. Renommez l'élément.";
        }

        if (entry.IsLink)
        {
            return null;
        }

        if (entry.IsCloud)
        {
            return "Cet élément est géré par OneDrive ou un service en ligne équivalent.";
        }

        if (entry.IsSpecial)
        {
            return "Ce type d'élément particulier ne peut pas être copié fidèlement.";
        }

        return entry.IsEncrypted ? "Cet élément est chiffré par Windows : il pourrait devenir illisible une fois copié." : null;
    }
}
