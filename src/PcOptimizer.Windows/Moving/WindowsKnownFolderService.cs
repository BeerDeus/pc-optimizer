using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PcOptimizer.Core.Moving;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Moving;

/// <summary>Emplacements officiels de Bureau, Documents… Change l'emplacement enregistré, jamais les fichiers.</summary>
public sealed class WindowsKnownFolderService(ISystemLocationsProvider locations, IOneDriveDetector oneDrive) : IKnownFolderService
{
    // KF_FLAG_DONT_VERIFY : l'emplacement enregistré, même si le dossier est absent (disque débranché).
    private const uint DoNotVerify = 0x4000;

    private const string UserShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    private static readonly Dictionary<KnownFolderId, (Guid Id, string Name)> Folders = new()
    {
        [KnownFolderId.Desktop] = (new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "Bureau"),
        [KnownFolderId.Documents] = (new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), "Documents"),
        [KnownFolderId.Downloads] = (new("374DE290-123F-4565-9164-39C4925E467B"), "Téléchargements"),
        [KnownFolderId.Music] = (new("4BD8D571-6D19-48D3-BE97-422220080E43"), "Musique"),
        [KnownFolderId.Pictures] = (new("33E28130-4E1E-4676-835A-98395C3BC3BB"), "Images"),
        [KnownFolderId.Videos] = (new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), "Vidéos"),
    };

    public IReadOnlyList<KnownFolder> List()
    {
        var drive = locations.Get().SystemDrive;
        var result = new List<KnownFolder>();
        foreach (var (id, (_, name)) in Folders)
        {
            string path;
            try
            {
                path = GetPath(id);
            }
            catch (IOException)
            {
                // Dossier supprimé par une stratégie d'entreprise : il n'est simplement pas proposé.
                continue;
            }

            result.Add(new()
            {
                Id = id,
                DisplayName = name,
                CurrentPath = path,
                IsOnSystemDrive = path.StartsWith(drive, WindowsPath.Comparison),
                IsOneDriveRedirected = oneDrive.FindOneDriveRoot(path) is not null,
            });
        }

        return result;
    }

    public string GetPath(KnownFolderId id)
    {
        var result = MoveNative.SHGetKnownFolderPath(in FolderOf(id), DoNotVerify, 0, out var pointer);
        try
        {
            return result == 0 && Marshal.PtrToStringUni(pointer) is { Length: > 0 } path
                ? path
                : throw new IOException("Emplacement illisible : " + Reason(result));
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    public void SetPath(KnownFolderId id, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var result = MoveNative.SHSetKnownFolderPath(in FolderOf(id), 0, 0, path);
        if (result != 0)
        {
            throw new IOException("Emplacement refusé : " + Reason(result));
        }

        // Windows n'écrit le registre sur le disque que plus tard : une coupure dans l'intervalle annulerait ce changement.
        using var key = Registry.CurrentUser.OpenSubKey(UserShellFolders);
        if (key is not null)
        {
            _ = MoveNative.RegFlushKey(key.Handle);
        }
    }

    private static ref readonly Guid FolderOf(KnownFolderId id) =>
        ref CollectionsMarshal.GetValueRefOrNullRef(Folders, id).Id;

    private static string Reason(int result) => new Win32Exception(result).Message;
}
