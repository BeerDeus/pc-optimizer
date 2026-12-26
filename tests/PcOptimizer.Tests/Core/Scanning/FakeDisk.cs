using System.IO;
using PcOptimizer.Core.Scanning;

namespace PcOptimizer.Tests.Core.Scanning;

/// <summary>Disque fictif en mémoire. Aucun de ces chemins n'est lu sur le vrai disque.</summary>
internal sealed class FakeDisk : IDirectoryEnumerator
{
    public static DateTimeOffset Date { get; } = new(2020, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, List<RawEntry>> _folders = new(StringComparer.OrdinalIgnoreCase) { [@"C:\"] = [] };
    private readonly Dictionary<string, Exception> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _listed = [];

    /// <summary>Appelé à chaque liste, sur le thread de l'analyse.</summary>
    public Action<string>? OnList { get; set; }

    public IReadOnlyCollection<string> Listed
    {
        get
        {
            lock (_listed)
            {
                return [.. _listed];
            }
        }
    }

    public FakeDisk Folder(string path)
    {
        if (!_folders.ContainsKey(path))
        {
            Folder(ParentOf(path));
            _folders[path] = [];
            Add(path, new() { Name = NameOf(path), IsDirectory = true });
        }

        return this;
    }

    public FakeDisk File(string path, long size, ulong id = 0, long? logical = null, bool cloud = false, DateTimeOffset? date = null)
    {
        Folder(ParentOf(path));
        Add(path, new()
        {
            Name = NameOf(path),
            IsDirectory = false,
            SizeOnDisk = size,
            LogicalSize = logical ?? size,
            FileId = id,
            IsCloudOnly = cloud,
            LastWrite = date ?? Date,
        });
        return this;
    }

    /// <summary>Lien vers un dossier : le lister renverrait le contenu de la cible, comme sur un vrai disque.</summary>
    public FakeDisk Link(string path, string target)
    {
        Folder(ParentOf(path));
        Add(path, new() { Name = NameOf(path), IsDirectory = true, IsLink = true });
        _folders[path] = _folders[target];
        return this;
    }

    public FakeDisk CloudFolder(string path)
    {
        Folder(ParentOf(path));
        Add(path, new() { Name = NameOf(path), IsDirectory = true, IsCloudOnly = true });
        _errors[path] = new InvalidOperationException("Un dossier en ligne ne doit jamais être listé.");
        return this;
    }

    public FakeDisk Fail(string path, Exception error)
    {
        Folder(path);
        _errors[path] = error;
        return this;
    }

    public IReadOnlyList<RawEntry> List(string directory)
    {
        OnList?.Invoke(directory);
        lock (_listed)
        {
            Assert.True(_listed.Add(directory), "Dossier listé deux fois : " + directory);
        }

        return _errors.TryGetValue(directory, out var error) ? throw error : _folders[directory];
    }

    private void Add(string path, RawEntry entry) => _folders[ParentOf(path)].Add(entry);

    private static string ParentOf(string path)
    {
        var separator = path.LastIndexOf('\\');
        return separator == 2 ? path[..3] : path[..separator];
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('\\') + 1)..];
}

/// <summary>Progression reçue immédiatement, sur le thread de l'analyse.</summary>
internal sealed class ProgressRecorder<T> : IProgress<T>
{
    private readonly List<T> _values = [];

    public IReadOnlyList<T> Values
    {
        get
        {
            lock (_values)
            {
                return [.. _values];
            }
        }
    }

    public void Report(T value)
    {
        lock (_values)
        {
            _values.Add(value);
        }
    }
}
