using System.Runtime.InteropServices;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>Lit les volumes ayant une lettre. Un lecteur qui ne répond pas à temps garde sa lettre, le reste vaut <c>null</c>.</summary>
internal static class VolumeReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public static async Task<IReadOnlyList<VolumeInfo>> ReadAllAsync(CancellationToken cancellationToken)
    {
        // Lettres et types viennent du gestionnaire d'objets : aucun lecteur n'est interrogé ici.
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var volumes = DriveInfo.GetDrives().Select(drive => new VolumeInfo
        {
            Root = drive.Name,
            Kind = ToKind(drive.DriveType),
            IsSystem = string.Equals(drive.Name, systemRoot, StringComparison.OrdinalIgnoreCase),
        });
        return await Task.WhenAll(volumes.Select(volume => ReadAsync(volume, cancellationToken))).ConfigureAwait(false);
    }

    private static async Task<VolumeInfo> ReadAsync(VolumeInfo volume, CancellationToken cancellationToken)
    {
        // Le lien avec les disques est lu à part : un volume verrouillé par BitLocker n'a pas de taille lisible, mais il a un disque.
        var disks = volume.Kind is VolumeKind.Fixed or VolumeKind.Removable
            ? BoundedRead.TryRunAsync(_ => ReadDiskNumbers(volume.Root), [], Timeout, cancellationToken)
            : Task.FromResult<IReadOnlyList<int>>([]);
        var details = BoundedRead.TryRunAsync(_ => ReadDetails(volume), volume, Timeout, cancellationToken);
        await Task.WhenAll(disks, details).ConfigureAwait(false);
        return await details.ConfigureAwait(false) with { DiskNumbers = await disks.ConfigureAwait(false) };
    }

    private static unsafe VolumeInfo ReadDetails(VolumeInfo volume)
    {
        DiagnosticsNative.SilenceDriveErrors();
        if (volume.Kind is VolumeKind.Optical or VolumeKind.Removable && !HasMedia(volume))
        {
            return volume;
        }

        var label = new char[261];
        var fileSystem = new char[261];
        fixed (char* labelPointer = label)
        fixed (char* fileSystemPointer = fileSystem)
        {
            if (DiagnosticsNative.GetVolumeInformation(
                volume.Root, labelPointer, (uint)label.Length, out var serial, out _, out _, fileSystemPointer, (uint)fileSystem.Length))
            {
                volume = volume with
                {
                    Label = DiagnosticsNative.UntilNull(label),
                    FileSystem = DiagnosticsNative.UntilNull(fileSystem),
                    SerialNumber = $"{serial >> 16:X4}-{serial & 0xFFFF:X4}",
                };
            }
        }

        try
        {
            var drive = new DriveInfo(volume.Root);
            var (total, free) = (drive.TotalSize, drive.AvailableFreeSpace);
            return volume with { TotalBytes = Plausible.Positive(total), FreeBytes = total > 0 ? free : null };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Volume verrouillé, non formaté ou retiré entre-temps : sa taille reste inconnue.
            return volume;
        }
    }

    /// <summary>Demande au lecteur s'il contient un support, sans essayer d'en lire le contenu.</summary>
    private static bool HasMedia(VolumeInfo volume)
    {
        using var device = PhysicalDiskReader.OpenDevice(DevicePath(volume.Root));
        if (device.IsInvalid)
        {
            return volume.Kind != VolumeKind.Optical;
        }

        if (DiagnosticsNative.Query(device, DiagnosticsNative.IoctlStorageCheckVerify2, [], 4) is not null)
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        return volume.Kind == VolumeKind.Optical
            ? error == DiagnosticsNative.ErrorMediaChanged
            : error is not (DiagnosticsNative.ErrorNotReady or DiagnosticsNative.ErrorNoMediaInDrive);
    }

    private static IReadOnlyList<int> ReadDiskNumbers(string root)
    {
        DiagnosticsNative.SilenceDriveErrors();
        using var device = PhysicalDiskReader.OpenDevice(DevicePath(root));
        if (device.IsInvalid)
        {
            return [];
        }

        // Un volume agrandi ou réparti occupe plusieurs zones : la réponse n'a pas de taille connue d'avance.
        for (var size = 512; size <= 65_536; size *= 4)
        {
            if (DiagnosticsNative.Query(device, DiagnosticsNative.IoctlVolumeGetDiskExtents, [], size) is { } extents)
            {
                return StorageBuffers.DiskExtents(extents);
            }

            if (Marshal.GetLastPInvokeError() != DiagnosticsNative.ErrorMoreData)
            {
                break;
            }
        }

        return [];
    }

    private static string DevicePath(string root) => @"\\.\" + root.TrimEnd('\\');

    private static VolumeKind ToKind(DriveType type) => type switch
    {
        DriveType.Fixed => VolumeKind.Fixed,
        DriveType.Removable => VolumeKind.Removable,
        DriveType.Network => VolumeKind.Network,
        DriveType.CDRom => VolumeKind.Optical,
        DriveType.Ram => VolumeKind.Ram,
        _ => VolumeKind.Unknown,
    };
}
