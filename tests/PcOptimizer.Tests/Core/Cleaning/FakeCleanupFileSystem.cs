using System.IO;
using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Tests.Core.Cleaning;

/// <summary>Disque fictif en mémoire. Reproduit les refus de Windows utiles au nettoyage.</summary>
internal sealed class FakeCleanupFileSystem : ICleanupFileSystem
{
    public static readonly DateTimeOffset Now = new(2025, 6, 15, 12, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Old = Now.AddDays(-30);

    private readonly Dictionary<string, Node> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private ulong _nextId = 1;

    public List<string> Opened { get; } = [];

    public List<string> Listed { get; } = [];

    /// <summary>Exécuté juste avant l'ouverture d'un élément : permet de le remplacer après l'analyse.</summary>
    public Action<string>? BeforeOpen { get; set; }

    public Action<string>? AfterDelete { get; set; }

    public sealed class Node
    {
        public required bool IsDirectory { get; init; }

        public DateTimeOffset Created { get; set; } = Old;

        public DateTimeOffset LastWrite { get; set; } = Old;

        public DateTimeOffset? Changed { get; set; } = Old;

        public long Size { get; set; }

        public bool IsLink { get; set; }

        public bool IsUnidentified { get; set; }

        public bool IsCloudOnly { get; set; }

        public bool IsLocked { get; set; }

        public bool IsDenied { get; set; }

        /// <summary>Emplacement réel si l'élément est vu à travers un lien.</summary>
        public string? FinalPath { get; set; }

        public ulong Id { get; set; }
    }

    public Node File(string path, long size = 100, DateTimeOffset? date = null)
    {
        Folders(Parent(path));
        return _nodes[path] = new Node
        {
            IsDirectory = false, Size = size, Created = date ?? Old, LastWrite = date ?? Old, Changed = date ?? Old, Id = _nextId++,
        };
    }

    public Node Folder(string path)
    {
        Folders(path);
        return _nodes[path];
    }

    public Node Link(string path)
    {
        Folders(Parent(path));
        return _nodes[path] = new Node { IsDirectory = true, IsLink = true, Id = _nextId++ };
    }

    /// <summary>Second nom d'un même fichier.</summary>
    public void HardLink(string path, string existing)
    {
        var node = File(path, _nodes[existing].Size);
        node.Id = _nodes[existing].Id;
    }

    public bool Exists(string path) => _nodes.ContainsKey(path);

    public Node this[string path] => _nodes[path];

    public void Remove(string path) => _nodes.Remove(path);

    public CleanupFolder List(string directory)
    {
        var final = directory;
        directory = directory.TrimEnd('\\');
        Listed.Add(directory);
        if (directory.Length > 2)
        {
            var node = Get(directory);
            final = node.FinalPath ?? directory;
            Assert.False(node.IsUnidentified, "Un élément de nature inconnue a été parcouru : " + directory);
            Assert.False(node.IsLink, "Un lien a été parcouru : " + directory);
            Assert.False(node.IsCloudOnly, "Un dossier en ligne a été parcouru : " + directory);
            if (node.IsDenied)
            {
                throw new UnauthorizedAccessException();
            }
        }

        return new(final, [.. _nodes.Where(n => IsChild(n.Key, directory)).Select(n => ToEntry(n.Key, n.Value))]);
    }

    public CleanupEntry? Find(string path) => _nodes.TryGetValue(path, out var node) ? ToEntry(path, node) : null;

    public ICleanupHandle Open(string path, CleanupAccess access)
    {
        BeforeOpen?.Invoke(path);
        Opened.Add(path);
        var node = Get(path);
        Assert.False(node.IsCloudOnly, "Un fichier en ligne a été ouvert : " + path);
        if (node.IsDenied)
        {
            throw new UnauthorizedAccessException();
        }

        return node.IsLocked && access != CleanupAccess.Inspect ? throw Error(32) : new Handle(this, path, node, access);
    }

    private static IOException Error(int code) => new("Erreur fictive", unchecked((int)0x8007_0000) | code);

    private static CleanupEntry ToEntry(string path, Node node) => new()
    {
        Name = path[(path.LastIndexOf('\\') + 1)..],
        IsDirectory = node.IsDirectory,
        IsLink = node.IsLink,
        IsUnidentified = node.IsUnidentified,
        IsCloudOnly = node.IsCloudOnly,
        Size = node.Size,
        LastWrite = node.LastWrite,
        Created = node.Created,
    };

    private static bool IsChild(string path, string directory) =>
        path.LastIndexOf('\\') == directory.Length && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase);

    private static string Parent(string path) => path[..path.LastIndexOf('\\')];

    private Node Get(string path) => _nodes.GetValueOrDefault(path) ?? throw new FileNotFoundException();

    private void Folders(string path)
    {
        while (path.Length > 2 && !_nodes.ContainsKey(path))
        {
            _nodes[path] = new Node { IsDirectory = true, Id = _nextId++ };
            path = Parent(path);
        }
    }

    private sealed class Handle(FakeCleanupFileSystem owner, string path, Node node, CleanupAccess access) : ICleanupHandle
    {
        public string FinalPath => node.FinalPath ?? path;

        public bool IsDirectory => node.IsDirectory;

        public bool IsLink => node.IsLink;

        public bool IsCloudOnly => node.IsCloudOnly;

        public long SizeOnDisk => node.Size;

        public DateTimeOffset LastWrite => node.LastWrite;

        public DateTimeOffset Created => node.Created;

        public DateTimeOffset? Changed => node.Changed;

        public uint LinkCount => (uint)owner._nodes.Values.Count(n => n.Id == node.Id);

        public (uint Volume, ulong File) Identity => (1, node.Id);

        public void Delete()
        {
            Assert.NotEqual(CleanupAccess.Inspect, access);
            if (owner._nodes.Keys.Any(k => IsChild(k, path)))
            {
                throw Error(145);
            }

            owner._nodes.Remove(path);
            if (owner._nodes.TryGetValue(Parent(path), out var parent))
            {
                // Comme NTFS : retirer un élément change la date du dossier.
                parent.LastWrite = Now;
                parent.Changed = Now;
            }

            owner.AfterDelete?.Invoke(path);
        }

        public void Dispose()
        {
        }
    }
}

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
