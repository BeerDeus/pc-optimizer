using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Corbeille par les fonctions de Windows. Limitée par Windows à l'utilisateur courant.</summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    public IReadOnlyList<RecycleBinUsage> Query() => OnShellThread(() =>
    {
        var usages = new List<RecycleBinUsage>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            var info = new CleaningNative.RecycleBinInfo { StructureSize = (uint)Unsafe.SizeOf<CleaningNative.RecycleBinInfo>() };
            if (CleaningNative.QueryRecycleBin(drive.Name, ref info) >= 0)
            {
                usages.Add(new(drive.Name, info.Bytes, info.Items));
            }
        }

        return usages;
    });

    public void Empty(string root)
    {
        // Une racine vide ou nulle viderait la Corbeille de TOUS les disques.
        if (root is not [>= 'A' and <= 'Z', ':', '\\'])
        {
            throw new ArgumentException("Racine de disque attendue.", nameof(root));
        }

        var result = OnShellThread(() => CleaningNative.EmptyRecycleBin(0, root, CleaningNative.EmptyRecycleBinSilently));
        if (result < 0)
        {
            throw new IOException(Marshal.GetPInvokeErrorMessage(result), result);
        }
    }

    /// <summary>Les fonctions du Shell attendent un thread STA.</summary>
    private static T OnShellThread<T>(Func<T> action)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception e)
            {
                error = e;
            }
        })
        { IsBackground = true, Name = "Corbeille" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error is null ? result! : throw new IOException("Corbeille inaccessible.", error);
    }
}
