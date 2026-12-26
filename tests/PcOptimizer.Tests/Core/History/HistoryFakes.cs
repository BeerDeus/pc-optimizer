using System.IO;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.History;

namespace PcOptimizer.Tests.Core.History;

internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Dossier temporaire propre à un test, supprimé à la fin.</summary>
internal sealed class CoreTempFolder : IDisposable
{
    public CoreTempFolder() => Root = Directory.CreateTempSubdirectory("pcopt-core-").FullName;

    public string Root { get; }

    public string File(string name) => Path.Combine(Root, name);

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

internal sealed class MemoryHistoryStore : IHistoryStore
{
    private readonly List<HistoryEntry> _entries = [];

    public bool FailsToWrite { get; set; }

    /// <summary>Tout ce qui a été ajouté, dans l'ordre, remplacements compris.</summary>
    public List<HistoryEntry> Appended { get; } = [];

    public void Append(HistoryEntry entry)
    {
        ThrowIfNeeded();
        Appended.Add(entry);
        _entries.RemoveAll(e => e.Id == entry.Id);
        _entries.Insert(0, entry);
    }

    public void MarkUndone(Guid id, DateTimeOffset date)
    {
        ThrowIfNeeded();
        var index = _entries.FindIndex(e => e.Id == id);
        if (index >= 0)
        {
            _entries[index] = _entries[index] with { UndoneAt = date };
        }
    }

    public IReadOnlyList<HistoryEntry> Load() => [.. _entries];

    private void ThrowIfNeeded()
    {
        if (FailsToWrite)
        {
            throw new IOException("disque plein");
        }
    }
}

internal static class Entries
{
    public static HistoryEntry Create(
        string title = "Nettoyage",
        HistoryKind kind = HistoryKind.Cleanup,
        ActionOutcome outcome = ActionOutcome.Succeeded,
        DateTimeOffset? date = null,
        long? freed = null,
        UndoToken? undo = null) => new()
    {
        Id = Guid.NewGuid(),
        Date = date ?? new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero),
        Kind = kind,
        Title = title,
        Summary = "Terminé.",
        Outcome = outcome,
        FreedBytes = freed,
        Undo = undo,
    };
}
