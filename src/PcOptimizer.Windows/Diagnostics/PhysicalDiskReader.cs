using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Diagnostics;

/// <summary>
/// Interroge directement les disques physiques. Les handles sont ouverts sans aucun droit d'accès :
/// cela suffit pour ces requêtes, fonctionne sans administrateur et rend toute écriture impossible.
/// </summary>
internal static class PhysicalDiskReader
{
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan IdentityTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Avis de Windows sur les disques ; liste vide si le service de stockage ne répond pas.</summary>
    public static Task<IReadOnlyList<WindowsDiskStatus>> ReadWindowsStatusAsync(CancellationToken cancellationToken) =>
        BoundedRead.TryRunAsync(
            token => HardwareRows.PhysicalDisks(WmiReader.Query(WmiReader.Storage, "SELECT * FROM MSFT_PhysicalDisk", token)),
            [],
            TimeSpan.FromSeconds(12),
            cancellationToken);

    /// <summary>Tous les disques présents. Un disque muet garde son numéro, le reste vaut <c>null</c>.</summary>
    public static async Task<IReadOnlyList<DiskProbe>> ReadAllAsync(CancellationToken cancellationToken)
    {
        var numbers = await BoundedRead.TryRunAsync(_ => ListNumbers(), [], ListTimeout, cancellationToken).ConfigureAwait(false);
        return await Task.WhenAll(numbers.Select(number => ReadAsync(number, cancellationToken))).ConfigureAwait(false);
    }

    public static SafeFileHandle OpenDevice(string path) =>
        FileNative.CreateFile(path, 0, FileNative.ShareAll, 0, FileNative.OpenExisting, 0, 0);

    private static async Task<DiskProbe> ReadAsync(int number, CancellationToken cancellationToken)
    {
        var identity = BoundedRead.TryRunAsync(
            _ => ReadIdentity(number), new DiskProbe { Number = number }, IdentityTimeout, cancellationToken);
        var health = BoundedRead.TryRunAsync(
            _ => ReadHealth(number), new DiskHealthProbe(), HealthTimeout, cancellationToken);
        await Task.WhenAll(identity, health).ConfigureAwait(false);
        return await identity.ConfigureAwait(false) with { Health = await health.ConfigureAwait(false) };
    }

    private static unsafe IReadOnlyList<int> ListNumbers()
    {
        for (var size = 32_768; size <= 1_048_576; size *= 2)
        {
            var buffer = new char[size];
            uint length;
            fixed (char* pointer = buffer)
            {
                length = DiagnosticsNative.QueryDosDevice(null, pointer, (uint)buffer.Length);
            }

            if (length > 0)
            {
                return StorageBuffers.PhysicalDriveNumbers(buffer.AsSpan(0, (int)length));
            }

            if (Marshal.GetLastPInvokeError() != DiagnosticsNative.ErrorInsufficientBuffer)
            {
                break;
            }
        }

        return [];
    }

    private static DiskProbe ReadIdentity(int number)
    {
        DiagnosticsNative.SilenceDriveErrors();
        using var disk = OpenDevice($@"\\.\PhysicalDrive{number}");
        if (disk.IsInvalid)
        {
            return new DiskProbe { Number = number };
        }

        return new DiskProbe
        {
            Number = number,
            Device = StorageBuffers.DeviceDescriptor(Property(disk, DiagnosticsNative.StorageDeviceProperty, 4096)),
            SeekPenalty = StorageBuffers.FlagDescriptor(Property(disk, DiagnosticsNative.StorageDeviceSeekPenaltyProperty, 16)),
            SupportsTrim = StorageBuffers.FlagDescriptor(Property(disk, DiagnosticsNative.StorageDeviceTrimProperty, 16)),
            SizeBytes = StorageBuffers.DiskSize(DiagnosticsNative.Query(disk, DiagnosticsNative.IoctlDiskGetDriveGeometryEx, [], 256)),
        };
    }

    private static DiskHealthProbe ReadHealth(int number)
    {
        DiagnosticsNative.SilenceDriveErrors();
        using var disk = OpenDevice($@"\\.\PhysicalDrive{number}");
        if (disk.IsInvalid)
        {
            return new DiskHealthProbe();
        }

        // STORAGE_PREDICT_FAILURE : un entier (0 = rien à signaler) puis, en SATA, le secteur SMART.
        var prediction = DiagnosticsNative.Query(disk, DiagnosticsNative.IoctlStoragePredictFailure, [], 516);
        return new DiskHealthProbe
        {
            Nvme = ReadNvme(disk, DiagnosticsNative.StorageDeviceProtocolSpecificProperty)
                ?? ReadNvme(disk, DiagnosticsNative.StorageAdapterProtocolSpecificProperty),
            TemperatureCelsius =
                StorageBuffers.Temperature(Property(disk, DiagnosticsNative.StorageDeviceTemperatureProperty, 1024)),
            PredictsFailure = prediction is { Length: >= 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(prediction) != 0 : null,
            Ata = prediction is { Length: > 4 } ? AtaSmartData.Parse(prediction.AsSpan(4)) : null,
        };
    }

    private static NvmeSmartLog? ReadNvme(SafeFileHandle disk, uint propertyId)
    {
        var query = StorageBuffers.NvmeHealthQuery(propertyId);
        return StorageBuffers.NvmeHealthResponse(
            DiagnosticsNative.Query(disk, DiagnosticsNative.IoctlStorageQueryProperty, query, query.Length));
    }

    private static byte[]? Property(SafeFileHandle disk, uint propertyId, int outputSize)
    {
        // STORAGE_PROPERTY_QUERY : identifiant, type de requête (0 = standard), octet de remplissage aligné sur 4.
        Span<byte> query = stackalloc byte[12];
        query.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(query, propertyId);
        return DiagnosticsNative.Query(disk, DiagnosticsNative.IoctlStorageQueryProperty, query, outputSize);
    }
}
