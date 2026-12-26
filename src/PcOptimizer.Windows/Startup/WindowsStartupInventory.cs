using System.Diagnostics;
using Microsoft.Win32;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Startup;
using PcOptimizer.Core.Startup.Parsing;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Startup;

/// <param name="Issues">Ce qui n'a pas pu être lu : à dire à l'utilisateur, car la liste est alors incomplète.</param>
public sealed record StartupInventorySnapshot(IReadOnlyList<StartupEntry> Entries, IReadOnlyList<ActionIssue> Issues);

/// <summary>
/// Programmes lancés à l'ouverture de session. Lecture seule, sans droits administrateur.
/// RunOnce est ignoré volontairement : ces commandes s'exécutent une fois puis disparaissent.
/// </summary>
public sealed class WindowsStartupInventory : IStartupInventory
{
    private const string ManagedByPolicy = "Ce réglage est imposé par votre organisation.";
    private const string AlsoOnSchedule =
        "Cette tâche s'exécute aussi à heure fixe, par exemple pour des mises à jour. La désactiver arrêterait aussi ce travail.";

    private static readonly StartupSource[] AllSources = Enum.GetValues<StartupSource>();

    private readonly Func<StartupEntry, string?> _protection;
    private readonly IReadOnlyList<StartupSource> _sources;
    private readonly StartupCommandEnvironment _environment;

    /// <param name="protection">Raison de protéger une entrée, ou <c>null</c> si elle est modifiable.</param>
    public WindowsStartupInventory(Func<StartupEntry, string?> protection)
        : this(protection, StartupLocations.ReadSystem(), new WindowsScheduledTasks(), AllSources)
    {
    }

    internal WindowsStartupInventory(
        Func<StartupEntry, string?> protection,
        StartupLocations locations,
        IScheduledTasks tasks,
        IReadOnlyList<StartupSource>? sources = null)
    {
        ArgumentNullException.ThrowIfNull(protection);
        _protection = protection;
        _sources = sources ?? AllSources;
        Locations = locations;
        Tasks = tasks;
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        _environment = new StartupCommandEnvironment
        {
            GetVariable = Environment.GetEnvironmentVariable,
            FileExists = path => LocalFile.Inspect(path).IsFile,
            SearchDirectories = [system, Environment.GetFolderPath(Environment.SpecialFolder.Windows)],
        };
    }

    internal static IReadOnlyList<StartupSource> MachineSources { get; } =
        [.. AllSources.Where(StartupEntryId.IsMachineWide)];

    internal StartupLocations Locations { get; }

    internal IScheduledTasks Tasks { get; }

    /// <summary>
    /// Pour le processus administrateur : seulement ce qui est commun à la machine. Sous un autre compte,
    /// les entrées personnelles ne seraient pas celles de l'utilisateur.
    /// </summary>
    public static WindowsStartupInventory ForMachine(Func<StartupEntry, string?> protection) =>
        new(protection, StartupLocations.ReadSystem(), new WindowsScheduledTasks(), MachineSources);

    public async Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken).ConfigureAwait(false)).Entries;

    /// <summary>Comme <see cref="ListAsync"/>, avec les sources illisibles.</summary>
    public Task<StartupInventorySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // WaitAsync : l'annulation rend la main tout de suite, même si un service Windows tarde à répondre.
        return StaThread.Run(() => Read(cancellationToken)).WaitAsync(cancellationToken);
    }

    /// <summary>Relit une seule source. Lève une exception si elle est illisible. À appeler depuis <see cref="StaThread"/>.</summary>
    internal IReadOnlyList<StartupEntry> ReadSource(
        StartupSource source, ICollection<ActionIssue> issues, CancellationToken cancellationToken)
    {
        if (!_sources.Contains(source))
        {
            throw new InvalidOperationException("Ce programme ne peut pas être modifié ici.");
        }

        var entries = source switch
        {
            StartupSource.FolderUser => ReadFolder(source, Locations.UserFolder, issues, cancellationToken),
            StartupSource.FolderMachine => ReadFolder(source, Locations.MachineFolder, issues, cancellationToken),
            StartupSource.PackagedApp => ReadPackagedApps(issues, cancellationToken),
            StartupSource.ScheduledTask => ReadTasks(issues, cancellationToken),
            _ => ReadRunKey(source, cancellationToken),
        };
        return [.. entries.Select(e => e with { ProtectedReason = e.ProtectedReason ?? _protection(e) })];
    }

    private StartupInventorySnapshot Read(CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        var issues = new List<ActionIssue>();
        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                entries.AddRange(ReadSource(source, issues, cancellationToken));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Chaque source est isolée : une clé illisible ne cache pas les autres programmes.
                issues.Add(new ActionIssue(Label(source), e.Message));
            }
        }

        return new StartupInventorySnapshot(entries, issues);
    }

    private List<StartupEntry> ReadRunKey(StartupSource source, CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        var (root, path) = Locations.RunKey(source);
        using var run = root.OpenRead(path);
        if (run is null)
        {
            return entries;
        }

        var approvals = Locations.ApprovedKey(source);
        using var approved = approvals.Root.OpenRead(approvals.Path);
        foreach (var name in run.GetValueNames())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.Length == 0
                || run.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command
                || string.IsNullOrWhiteSpace(command))
            {
                // Windows ne lance rien pour ces valeurs.
                continue;
            }

            var parsed = StartupCommandParser.Parse(command, _environment);
            var version = Version(parsed);
            entries.Add(Entry(source, name, parsed, version) with
            {
                Name = StartupNaming.Choose(name, version?.FileDescription, version?.ProductName, parsed),
                Command = command,
                IsEnabled = IsApproved(approved, name),
            });
        }

        return entries;
    }

    private List<StartupEntry> ReadFolder(
        StartupSource source, string? folder, ICollection<ActionIssue> issues, CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        var state = folder is null ? default : LocalFile.Inspect(folder);
        if (state.Exists == false)
        {
            return entries;
        }

        if (state.Exists is null)
        {
            throw new IOException("Le dossier Démarrage est inaccessible ou se trouve sur le réseau.");
        }

        var approvals = Locations.ApprovedKey(source);
        using var approved = approvals.Root.OpenRead(approvals.Path);
        foreach (var file in Directory.EnumerateFiles(folder!))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (command, parsed) = ReadStartupFile(file, issues);
            entries.Add(Entry(source, name, parsed, Version(parsed)) with
            {
                // Le nom du raccourci est celui que l'utilisateur voit dans le dossier.
                Name = Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stem ? stem : name,
                Command = command,
                IsEnabled = IsApproved(approved, name),
            });
        }

        return entries;
    }

    private (string? Command, StartupCommand Parsed) ReadStartupFile(string file, ICollection<ActionIssue> issues)
    {
        var extension = Path.GetExtension(file);
        if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            return (null, StartupCommand.Unknown);
        }

        if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return ($"\"{file}\"", new StartupCommand(file, false, null));
        }

        if (LocalFile.Inspect(file) is not { Exists: true, IsOnlineOnly: false })
        {
            return (null, StartupCommand.Unknown);
        }

        try
        {
            var (target, arguments) = ShellLinkReader.Read(file);
            return (CommandLine(target, arguments), StartupCommandParser.Parse(target, arguments, _environment));
        }
        catch (Exception e)
        {
            // Raccourci endommagé : l'entrée existe quand même et reste désactivable.
            issues.Add(new ActionIssue(Path.GetFileName(file), e.Message));
            return (null, StartupCommand.Unknown);
        }
    }

    private List<StartupEntry> ReadPackagedApps(ICollection<ActionIssue> issues, CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        using var apps = Locations.User.OpenRead(StartupLocations.PackagedApps);
        if (apps is null)
        {
            return entries;
        }

        var packages = new Lazy<ILookup<string, string>>(ReadPackages);
        foreach (var family in apps.GetSubKeyNames())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var package = apps.OpenSubKey(family);
                var tasks = package is null ? [] : ReadPackageTasks(package);
                if (tasks.Count == 0)
                {
                    continue;
                }

                var displayName = PackageName(family, packages.Value[family]);
                foreach (var (task, state) in tasks)
                {
                    entries.Add(Entry(StartupSource.PackagedApp, $@"{family}\{task}", StartupCommand.Unknown, null) with
                    {
                        Name = tasks.Count == 1 ? displayName : $"{displayName} ({task})",
                        IsEnabled = state is PackagedStartupState.Enabled or PackagedStartupState.EnabledByPolicy,
                        ProtectedReason = state is PackagedStartupState.EnabledByPolicy or PackagedStartupState.DisabledByPolicy
                            ? ManagedByPolicy
                            : null,
                    });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                issues.Add(new ActionIssue(StartupNaming.PackageFallback(family), e.Message));
            }
        }

        return entries;
    }

    private static List<(string Task, PackagedStartupState State)> ReadPackageTasks(RegistryKey package)
    {
        var tasks = new List<(string, PackagedStartupState)>();
        foreach (var name in package.GetSubKeyNames())
        {
            // Les autres sous-clés du paquet n'ont pas de valeur State.
            using var task = package.OpenSubKey(name);
            if (task?.GetValue(PackagedStartup.StateValue) is int state && Enum.IsDefined((PackagedStartupState)state))
            {
                tasks.Add((name, (PackagedStartupState)state));
            }
        }

        return tasks;
    }

    /// <summary>Famille de paquet → noms complets installés.</summary>
    private ILookup<string, string> ReadPackages()
    {
        using var packages = Locations.User.OpenRead(StartupLocations.InstalledPackages);
        return (packages?.GetSubKeyNames() ?? [])
            .Select(name => (Family: StartupNaming.PackageFamily(name), Name: name))
            .Where(p => p.Family is not null)
            .ToLookup(p => p.Family!, p => p.Name, StringComparer.OrdinalIgnoreCase);
    }

    private string PackageName(string family, IEnumerable<string> fullNames)
    {
        foreach (var fullName in fullNames)
        {
            using var package = Locations.User.OpenRead($@"{StartupLocations.InstalledPackages}\{fullName}");
            var name = package?.GetValue("DisplayName") as string;
            if (name?.StartsWith("@{", StringComparison.Ordinal) == true)
            {
                name = StartupNative.LoadIndirectString(name);
            }

            if (StartupNaming.Clean(name) is { } clean
                && clean[0] != '@'
                && !clean.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                return clean;
            }
        }

        return StartupNaming.PackageFallback(family);
    }

    private List<StartupEntry> ReadTasks(ICollection<ActionIssue> issues, CancellationToken cancellationToken)
    {
        var entries = new List<StartupEntry>();
        foreach (var task in Tasks.List(issues, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WindowsScheduledTasks.IsWindowsTask(task.Path))
            {
                continue;
            }

            if (ScheduledTaskDefinition.Parse(task.Xml) is not { } definition)
            {
                issues.Add(new ActionIssue(task.Path, "La définition de cette tâche est illisible."));
                continue;
            }

            if (!definition.RunsAtLogon)
            {
                continue;
            }

            var parsed = StartupCommandParser.Parse(definition.Program, definition.Arguments, _environment);
            var version = Version(parsed);
            var name = task.Path[(task.Path.LastIndexOf('\\') + 1)..];
            entries.Add(Entry(StartupSource.ScheduledTask, task.Path, parsed, version) with
            {
                Name = StartupNaming.Choose(name, version?.FileDescription, version?.ProductName, parsed),
                Command = CommandLine(definition.Program, definition.Arguments),
                IsEnabled = task.IsEnabled,
                ProtectedReason = definition.RunsOnSchedule ? AlsoOnSchedule : null,
            });
        }

        return entries;
    }

    private static StartupEntry Entry(StartupSource source, string name, StartupCommand parsed, FileVersionInfo? version) => new()
    {
        Id = StartupEntryId.Create(source, name),
        Name = name,
        Publisher = StartupNaming.Clean(version?.CompanyName),
        ExecutablePath = parsed.ExecutablePath,
        Source = source,
        IsEnabled = true,
        TargetMissing = parsed.TargetMissing,
        RequiresElevation = StartupEntryId.IsMachineWide(source),
    };

    /// <summary>Pour un programme générique (cmd, wscript…), son éditeur ne serait pas celui de ce qu'il lance.</summary>
    private static FileVersionInfo? Version(StartupCommand parsed) =>
        parsed is { ExecutablePath: { } path, TargetMissing: false } ? LocalFile.ReadVersion(path) : null;

    private static bool IsApproved(RegistryKey? approved, string name) =>
        StartupApprovedValue.Decode(approved?.GetValue(name) as byte[]).IsEnabled;

    private static string? CommandLine(string? program, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(program))
        {
            return null;
        }

        var quoted = program.Contains(' ', StringComparison.Ordinal) && !program.StartsWith('"') ? $"\"{program}\"" : program;
        return string.IsNullOrWhiteSpace(arguments) ? quoted : $"{quoted} {arguments}";
    }

    private static string Label(StartupSource source) => source switch
    {
        StartupSource.RegistryUser => "Vos programmes au démarrage",
        StartupSource.RegistryMachine => "Programmes de tous les utilisateurs",
        StartupSource.RegistryMachine32 => "Programmes 32 bits de tous les utilisateurs",
        StartupSource.FolderUser => "Votre dossier Démarrage",
        StartupSource.FolderMachine => "Dossier Démarrage commun",
        StartupSource.PackagedApp => "Applications du Microsoft Store",
        StartupSource.ScheduledTask => "Tâches planifiées",
        _ => source.ToString(),
    };
}
