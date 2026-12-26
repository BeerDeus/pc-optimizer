using PcOptimizer.Core.Moving;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Moving;

/// <summary>Programmes qui utilisent des fichiers, selon le Gestionnaire de redémarrage de Windows. Lecture seule.</summary>
public sealed unsafe class WindowsFileUserInspector : IFileUserInspector
{
    private const int KeyLength = 33;
    private const int MaxAttempts = 5;

    public IReadOnlyList<string> FindPrograms(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return [];
        }

        uint session;
        var key = stackalloc char[KeyLength];
        if (MoveNative.RmStartSession(&session, 0, key) != 0)
        {
            return [];
        }

        try
        {
            return Register(session, paths) ? Read(session) : [];
        }
        finally
        {
            _ = MoveNative.RmEndSession(session);
        }
    }

    private static bool Register(uint session, IReadOnlyList<string> paths)
    {
        var handles = new System.Runtime.InteropServices.GCHandle[paths.Count];
        var pointers = new nint[paths.Count];
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                // Une chaîne .NET se termine toujours par un zéro en mémoire.
                handles[i] = System.Runtime.InteropServices.GCHandle.Alloc(paths[i], System.Runtime.InteropServices.GCHandleType.Pinned);
                pointers[i] = handles[i].AddrOfPinnedObject();
            }

            fixed (nint* files = pointers)
            {
                return MoveNative.RmRegisterResources(session, (uint)paths.Count, (char**)files, 0, null, 0, null) == 0;
            }
        }
        finally
        {
            foreach (var handle in handles.Where(h => h.IsAllocated))
            {
                handle.Free();
            }
        }
    }

    private static List<string> Read(uint session)
    {
        uint capacity = 16;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var processes = new MoveNative.RestartManagerProcess[capacity];
            uint needed, reasons;
            var count = capacity;
            int error;
            fixed (MoveNative.RestartManagerProcess* pointer = processes)
            {
                error = MoveNative.RmGetList(session, &needed, &count, pointer, &reasons);
                if (error == 0)
                {
                    var names = new List<string>();
                    for (var i = 0; i < count; i++)
                    {
                        names.Add(new string(pointer[i].ApplicationName));
                    }

                    return [.. names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
                }
            }

            if (error != MoveNative.ErrorMoreData)
            {
                return [];
            }

            // La liste a pu grandir entre deux appels.
            capacity = needed + 8;
        }

        return [];
    }
}
