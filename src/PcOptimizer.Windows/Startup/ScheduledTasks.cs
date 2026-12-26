using System.Runtime.InteropServices.Marshalling;
using PcOptimizer.Core.Actions;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Startup;

internal sealed record ScheduledTask(string Path, string Xml, bool IsEnabled);

/// <summary>Séparé pour que les tests ne modifient jamais une vraie tâche.</summary>
internal interface IScheduledTasks
{
    /// <summary>Toutes les tâches lisibles hors « \Microsoft ». Ce qui est illisible est ajouté à <paramref name="issues"/>.</summary>
    IReadOnlyList<ScheduledTask> List(ICollection<ActionIssue> issues, CancellationToken cancellationToken);

    void SetEnabled(string path, bool enabled);
}

/// <summary>Planificateur de tâches de Windows, par COM. À utiliser depuis <see cref="StaThread"/>.</summary>
internal sealed class WindowsScheduledTasks : IScheduledTasks
{
    /// <summary>Les tâches de Windows lui-même : ni affichées, ni modifiables.</summary>
    private const string WindowsFolder = @"\Microsoft";

    public IReadOnlyList<ScheduledTask> List(ICollection<ActionIssue> issues, CancellationToken cancellationToken)
    {
        var tasks = new List<ScheduledTask>();
        WithRoot(root => ReadFolder(root, tasks, issues, cancellationToken));
        return tasks;
    }

    public void SetEnabled(string path, bool enabled)
    {
        if (IsWindowsTask(path))
        {
            throw new InvalidOperationException("Les tâches de Windows ne sont pas modifiables.");
        }

        WithRoot(root =>
        {
            root.GetTask(path, out var task);
            try
            {
                task.SetEnabled(enabled ? StartupNative.VariantTrue : StartupNative.VariantFalse);
            }
            finally
            {
                StartupNative.Release(task);
            }
        });
    }

    internal static bool IsWindowsTask(string path) =>
        path.Equals(WindowsFolder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(WindowsFolder + '\\', StringComparison.OrdinalIgnoreCase);

    private static void WithRoot(Action<StartupNative.ITaskFolder> work)
    {
        var service = StartupNative.Create<StartupNative.ITaskService>(StartupNative.TaskSchedulerClass);
        try
        {
            // Quatre valeurs vides : ce PC, avec le compte en cours.
            service.Connect(default, default, default, default);
            service.GetFolder(@"\", out var root);
            try
            {
                work(root);
            }
            finally
            {
                StartupNative.Release(root);
            }
        }
        finally
        {
            StartupNative.Release(service);
        }
    }

    private static void ReadFolder(
        StartupNative.ITaskFolder folder,
        List<ScheduledTask> tasks,
        ICollection<ActionIssue> issues,
        CancellationToken cancellationToken)
    {
        folder.GetPath(out var path);
        if (IsWindowsTask(path))
        {
            return;
        }

        Attempt(path, issues, () => ReadTasks(folder, path, tasks, issues, cancellationToken));
        Attempt(path, issues, () =>
        {
            folder.GetFolders(0, out var children);
            try
            {
                children.GetCount(out var count);
                for (var i = 1; i <= count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    children.GetItem(ComVariant.Create(i), out var child);
                    try
                    {
                        ReadFolder(child, tasks, issues, cancellationToken);
                    }
                    finally
                    {
                        StartupNative.Release(child);
                    }
                }
            }
            finally
            {
                StartupNative.Release(children);
            }
        });
    }

    private static void ReadTasks(
        StartupNative.ITaskFolder folder,
        string folderPath,
        List<ScheduledTask> tasks,
        ICollection<ActionIssue> issues,
        CancellationToken cancellationToken)
    {
        folder.GetTasks(StartupNative.IncludeHiddenTasks, out var collection);
        try
        {
            collection.GetCount(out var count);
            for (var i = 1; i <= count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = i;
                Attempt(folderPath, issues, () =>
                {
                    collection.GetItem(ComVariant.Create(index), out var task);
                    try
                    {
                        task.GetPath(out var path);
                        task.GetXml(out var xml);
                        task.GetEnabled(out var enabled);
                        tasks.Add(new ScheduledTask(path, xml, enabled != StartupNative.VariantFalse));
                    }
                    finally
                    {
                        StartupNative.Release(task);
                    }
                });
            }
        }
        finally
        {
            StartupNative.Release(collection);
        }
    }

    /// <summary>Une tâche endommagée ou protégée ne doit pas cacher les autres.</summary>
    private static void Attempt(string item, ICollection<ActionIssue> issues, Action read)
    {
        try
        {
            read();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            issues.Add(new ActionIssue(item, e.Message));
        }
    }
}
