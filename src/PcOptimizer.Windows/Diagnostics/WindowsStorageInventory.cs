using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>
/// Volumes et disques physiques, sans droits administrateur. Chaque lecteur est interrogé séparément avec un délai maximal :
/// un lecteur réseau absent ou un disque en panne ne bloque jamais les autres.
/// </summary>
public sealed class WindowsStorageInventory : IStorageInventory
{
    public Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadCoreAsync(cancellationToken), cancellationToken);

    private static async Task<StorageSnapshot> ReadCoreAsync(CancellationToken cancellationToken)
    {
        var volumes = VolumeReader.ReadAllAsync(cancellationToken);
        var probes = PhysicalDiskReader.ReadAllAsync(cancellationToken);
        var windowsDisks = PhysicalDiskReader.ReadWindowsStatusAsync(cancellationToken);
        await Task.WhenAll(volumes, probes, windowsDisks).ConfigureAwait(false);
        return StorageAssembler.Assemble(
            await probes.ConfigureAwait(false), await windowsDisks.ConfigureAwait(false), await volumes.ConfigureAwait(false));
    }
}
