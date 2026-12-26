using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace PcOptimizer.Windows.Interop;

/// <summary>
/// Raccourcis (shobjidl.h) et Planificateur de tâches (taskschd.h). L'ordre des méthodes est celui des en-têtes :
/// il fait partie du contrat binaire, d'où les méthodes déclarées sans être utilisées.
/// </summary>
internal static unsafe partial class StartupNative
{
    public static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    public static readonly Guid TaskSchedulerClass = new("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");

    /// <summary>GetPath sans réinterprétation ni recherche de la cible.</summary>
    public const uint GetRawPath = 4;

    /// <summary>STGM_READ | STGM_SHARE_DENY_NONE.</summary>
    public const uint StorageReadShared = 0x40;

    /// <summary>TASK_ENUM_HIDDEN.</summary>
    public const int IncludeHiddenTasks = 1;

    public const short VariantTrue = -1;
    public const short VariantFalse = 0;

    private const uint InProcessServer = 1;

    /// <summary>
    /// Crée un objet COM dans ce processus. L'enveloppe est unique : <see cref="Release"/> libère l'objet tout de suite,
    /// sur le thread qui l'a créé.
    /// </summary>
    public static T Create<T>(in Guid classId)
        where T : class
    {
        var unknown = new Guid("00000000-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(CoCreateInstance(in classId, 0, InProcessServer, in unknown, out var pointer));
        try
        {
            return (T)new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    public static void Release(object? instance) => (instance as ComObject)?.FinalRelease();

    /// <summary>Traduit « @{paquet?ms-resource://…} ». <c>null</c> si la ressource est introuvable.</summary>
    public static string? LoadIndirectString(string source)
    {
        var buffer = new char[1024];
        fixed (char* pointer = buffer)
        {
            if (SHLoadIndirectString(source, pointer, (uint)buffer.Length, 0) < 0)
            {
                return null;
            }
        }

        return Text(buffer);
    }

    public static string Text(char[] buffer)
    {
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHLoadIndirectString(string source, char* buffer, uint length, nint reserved);

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLink
    {
        void GetPath(char* path, int length, nint findData, uint flags);

        void GetIDList(out nint list);

        void SetIDList(nint list);

        void GetDescription(char* text, int length);

        void SetDescription(string text);

        void GetWorkingDirectory(char* path, int length);

        void SetWorkingDirectory(string path);

        void GetArguments(char* text, int length);

        void SetArguments(string text);

        void GetHotkey(out ushort key);

        void SetHotkey(ushort key);

        void GetShowCmd(out int command);

        void SetShowCmd(int command);

        void GetIconLocation(char* path, int length, out int index);

        void SetIconLocation(string path, int index);

        void SetRelativePath(string path, uint reserved);

        /// <summary>Ne jamais appeler : peut afficher une fenêtre et interroger le réseau.</summary>
        void Resolve(nint window, uint flags);

        void SetPath(string path);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        void Load(string path, uint mode);

        void Save(string path, int remember);

        void SaveCompleted(string path);

        void GetCurFile(out nint path);
    }

    /// <summary>Méthodes d'IDispatch, présentes en tête de toutes les interfaces du Planificateur.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("00020400-0000-0000-C000-000000000046")]
    internal partial interface IDispatch
    {
        void GetTypeInfoCount(out uint count);

        void GetTypeInfo(uint index, uint locale, out nint info);

        void GetIDsOfNames(Guid* reserved, char** names, uint count, uint locale, int* ids);

        void Invoke(int id, Guid* reserved, uint locale, ushort flags, void* parameters, void* result, void* exception, uint* argument);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85")]
    internal partial interface ITaskService : IDispatch
    {
        void GetFolder(string path, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<ITaskFolder>))] out ITaskFolder folder);

        void GetRunningTasks(int flags, out nint tasks);

        void NewTask(uint flags, out nint definition);

        void Connect(ComVariant server, ComVariant user, ComVariant domain, ComVariant password);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC")]
    internal partial interface ITaskFolder : IDispatch
    {
        void GetName(out string name);

        void GetPath(out string path);

        void GetFolder(string path, out nint folder);

        void GetFolders(int flags, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<ITaskFolderCollection>))] out ITaskFolderCollection folders);

        void CreateFolder(string name, ComVariant security, out nint folder);

        void DeleteFolder(string name, int flags);

        void GetTask(string path, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IRegisteredTask>))] out IRegisteredTask task);

        void GetTasks(int flags, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IRegisteredTaskCollection>))] out IRegisteredTaskCollection tasks);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("79184A66-8664-423F-97F1-637356A5D812")]
    internal partial interface ITaskFolderCollection : IDispatch
    {
        void GetCount(out int count);

        /// <summary>Indices à partir de 1.</summary>
        void GetItem(ComVariant index, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<ITaskFolder>))] out ITaskFolder folder);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("86627EB4-42A7-41E4-A4D9-AC33A72F2D52")]
    internal partial interface IRegisteredTaskCollection : IDispatch
    {
        void GetCount(out int count);

        /// <summary>Indices à partir de 1.</summary>
        void GetItem(ComVariant index, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IRegisteredTask>))] out IRegisteredTask task);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E")]
    internal partial interface IRegisteredTask : IDispatch
    {
        void GetName(out string name);

        void GetPath(out string path);

        void GetState(out int state);

        void GetEnabled(out short enabled);

        void SetEnabled(short enabled);

        void Run(ComVariant parameters, out nint running);

        void RunEx(ComVariant parameters, int flags, int session, string user, out nint running);

        void GetInstances(int flags, out nint running);

        void GetLastRunTime(out double date);

        void GetLastTaskResult(out int result);

        void GetNumberOfMissedRuns(out int count);

        void GetNextRunTime(out double date);

        void GetDefinition(out nint definition);

        void GetXml(out string xml);
    }
}
