using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Interop;
using PcOptimizer.Windows.Startup;

namespace PcOptimizer.Tests.Windows.Startup;

/// <summary>
/// Faux PC : une clé jetable sous HKCU\Software\PCOptimizer.Tests et deux dossiers temporaires.
/// Les vraies clés de démarrage, les vrais dossiers et les vraies tâches ne sont jamais atteints.
/// </summary>
internal sealed partial class StartupSandbox : IDisposable
{
    public const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    public const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    private const string Parent = @"Software\PCOptimizer.Tests";

    private readonly string _key = $@"{Parent}\{Guid.NewGuid():N}";

    public StartupSandbox()
    {
        Locations = new StartupLocations
        {
            User = new RegistryRoot(RegistryHive.CurrentUser, _key + @"\User\"),
            Machine = new RegistryRoot(RegistryHive.CurrentUser, _key + @"\Machine\"),
            UserFolder = Files.Folder("Démarrage utilisateur"),
            MachineFolder = Files.Folder("Démarrage commun"),
        };
        Inventory = new WindowsStartupInventory(e => Protection(e), Locations, Tasks);
        Writer = new WindowsStartupWriter(Inventory);
    }

    public TempFolder Files { get; } = new();

    public StartupLocations Locations { get; }

    public FakeTasks Tasks { get; } = new();

    public Func<StartupEntry, string?> Protection { get; set; } = _ => null;

    public WindowsStartupInventory Inventory { get; }

    public WindowsStartupWriter Writer { get; }

    public void Set(RegistryRoot root, string path, string name, object value, RegistryValueKind kind)
    {
        using var key = root.OpenOrCreate(path);
        key.SetValue(name, value, kind);
    }

    public object? Get(RegistryRoot root, string path, string name)
    {
        using var key = root.OpenRead(path);
        return key?.GetValue(name);
    }

    /// <summary>Contenu exact d'une clé : nom, type et octets bruts de chaque valeur.</summary>
    public string Dump(RegistryRoot root, string path)
    {
        using var key = root.OpenRead(path);
        return key is null
            ? "(absente)"
            : string.Join('\n', key.GetValueNames().Order(StringComparer.Ordinal).Select(name => $"{name}={Raw(key.Handle, name)}"));
    }

    public async Task<StartupEntry> Single(string id)
    {
        var entries = await Inventory.ListAsync(CancellationToken.None);
        return Assert.Single(entries, e => e.Id == id);
    }

    public static async Task CreateShortcut(string path, string target, string? arguments)
    {
        await StaThread.Run(() =>
        {
            var link = StartupNative.Create<StartupNative.IShellLink>(StartupNative.ShellLinkClass);
            try
            {
                link.SetPath(target);
                if (arguments is not null)
                {
                    link.SetArguments(arguments);
                }

                ((StartupNative.IPersistFile)link).Save(path, 1);
            }
            finally
            {
                StartupNative.Release(link);
            }

            return true;
        });
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        try
        {
            Registry.CurrentUser.DeleteSubKey(Parent, throwOnMissingSubKey: false);
        }
        catch (InvalidOperationException)
        {
            // Un autre test utilise encore la clé parente.
        }

        Files.Dispose();
    }

    private static string Raw(SafeRegistryHandle key, string name)
    {
        var size = 4096u;
        var data = new byte[size];
        Assert.Equal(0, RegQueryValueEx(key, name, 0, out var type, data, ref size));
        return $"{type}:{Convert.ToHexString(data, 0, (int)size)}";
    }

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegQueryValueEx(
        SafeRegistryHandle key, string name, nint reserved, out uint type, [Out] byte[] data, ref uint size);

    internal sealed class FakeTasks : IScheduledTasks
    {
        public List<ScheduledTask> Items { get; } = [];

        public Exception? Error { get; set; }

        public IReadOnlyList<ScheduledTask> List(ICollection<ActionIssue> issues, CancellationToken cancellationToken) =>
            Error is null ? [.. Items] : throw Error;

        public void SetEnabled(string path, bool enabled)
        {
            var index = Items.FindIndex(t => t.Path == path);
            Items[index] = Items[index] with { IsEnabled = enabled };
        }
    }
}
