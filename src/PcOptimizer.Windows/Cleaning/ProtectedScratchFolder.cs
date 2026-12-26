using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.FileSystem;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>
/// Dossier de travail réservé au système et aux administrateurs, pour les outils qui extraient et exécutent des fichiers.
/// C:\Windows\Temp ne convient pas tel quel : tout utilisateur peut y ajouter une DLL.
/// </summary>
internal sealed class ProtectedScratchFolder : IDisposable
{
    /// <summary>Sans héritage : SYSTEM et Administrateurs seulement, eux seuls propriétaires.</summary>
    internal const string Security = "O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";

    private const int DeletionAttempts = 6;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

    private readonly ScratchFolderCleaner _cleaner;

    private ProtectedScratchFolder(string path, ScratchFolderCleaner cleaner)
    {
        Path = path;
        _cleaner = cleaner;
    }

    public string Path { get; }

    /// <summary>
    /// Nom imprévisible, et protection posée par la création elle-même : à aucun moment le dossier n'existe sans elle.
    /// Un nom déjà pris est une erreur, jamais une réutilisation.
    /// </summary>
    /// <exception cref="IOException">Création impossible.</exception>
    public static unsafe ProtectedScratchFolder Create(string parent, ScratchFolderCleaner cleaner)
    {
        var path = System.IO.Path.Combine(parent, "PCOptimizer-" + RandomNumberGenerator.GetHexString(32, lowercase: true));
        var descriptor = new RawSecurityDescriptor(Security);
        var binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        fixed (byte* pointer = binary)
        {
            var attributes = new ElevationNative.SecurityAttributes
            {
                Length = (uint)sizeof(ElevationNative.SecurityAttributes),
                Descriptor = (nint)pointer,
            };
            if (!ElevationNative.CreateDirectory(ExtendedPath.Add(path), &attributes))
            {
                throw new IOException("Dossier de travail protégé impossible à créer. "
                    + Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
            }
        }

        return new(path, cleaner);
    }

    /// <summary>
    /// Un processus auxiliaire de DISM peut tenir ses fichiers quelques instants de plus. Un reste éventuel est protégé,
    /// et sera repris par le nettoyage des fichiers temporaires de Windows.
    /// </summary>
    public void Dispose()
    {
        for (var attempt = 1; !_cleaner.TryDelete(Path) && attempt < DeletionAttempts; attempt++)
        {
            Thread.Sleep(RetryDelay);
        }
    }
}
