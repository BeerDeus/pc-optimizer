using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

/// <summary>
/// Active SeBackup (lire), et SeRestore seulement pour supprimer, sur le jeton de ce processus, puis rétablit l'état précédent.
/// SeTakeOwnership n'est pas utilisé : il obligerait à modifier propriétaire et autorisations de chaque fichier.
/// </summary>
public sealed class BackupPrivileges : IBackupPrivileges
{
    private const string Backup = "SeBackupPrivilege";
    private const string Restore = "SeRestorePrivilege";

    public IDisposable EnableReading() => Enable(Backup);

    public IDisposable EnableDeletion() => Enable(Backup, Restore);

    private static Scope Enable(params string[] names)
    {
        if (!ElevationNative.OpenProcessToken(
            ElevationNative.GetCurrentProcess(), ElevationNative.TokenAdjustPrivileges | ElevationNative.TokenQuery, out var token))
        {
            throw Refused(Marshal.GetLastPInvokeError());
        }

        var scope = new Scope(token);
        try
        {
            foreach (var name in names)
            {
                scope.Enable(name);
            }

            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    private static UnauthorizedAccessException Refused(int error) =>
        new("Droits de sauvegarde refusés. " + new Win32Exception(error).Message);

    private sealed class Scope(SafeAccessTokenHandle token) : IDisposable
    {
        private readonly Stack<ElevationNative.TokenPrivilege> _previous = new();

        public unsafe void Enable(string name)
        {
            if (!ElevationNative.LookupPrivilegeValue(null, name, out var luid))
            {
                throw Refused(Marshal.GetLastPInvokeError());
            }

            var wanted = new ElevationNative.TokenPrivilege
            {
                Count = 1,
                LuidLow = unchecked((uint)luid),
                LuidHigh = (int)(luid >> 32),
                Attributes = ElevationNative.PrivilegeEnabled,
            };
            ElevationNative.TokenPrivilege previous = default;
            uint size;
            var success = ElevationNative.AdjustTokenPrivileges(
                token, false, &wanted, (uint)Unsafe.SizeOf<ElevationNative.TokenPrivilege>(), &previous, &size);

            // La fonction « réussit » aussi quand le privilège n'est pas détenu : seul le code d'erreur le dit.
            var error = Marshal.GetLastPInvokeError();
            if (!success || error == ElevationNative.ErrorNotAllAssigned)
            {
                throw Refused(error);
            }

            // Vide si le privilège était déjà actif : rien à rétablir.
            if (previous.Count == 1)
            {
                _previous.Push(previous);
            }
        }

        public unsafe void Dispose()
        {
            while (_previous.TryPop(out var previous))
            {
                ElevationNative.AdjustTokenPrivileges(token, false, &previous, 0, null, null);
            }

            token.Dispose();
        }
    }
}
