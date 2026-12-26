using System.Runtime.InteropServices;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Safety;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Common;

/// <summary>
/// Passe par l'API de l'Explorateur, jamais par une ligne de commande : un nom de fichier ne peut pas être
/// interprété comme un argument.
/// </summary>
public sealed class WindowsShellOpener : IShellOpener
{
    public Task<bool> ShowInExplorer(string path)
    {
        // Refuse aussi les noms spéciaux du shell (« shell:… », « ::{…} »), qui ouvriraient autre chose qu'un dossier.
        if (!WindowsPath.TryNormalize(path, out var normalized))
        {
            return Task.FromResult(false);
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(Show(normalized));
            }
            catch (Exception e)
            {
                completion.SetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "Ouverture de l'Explorateur",
        };

        // L'API exige COM en mode STA, et peut prendre plusieurs secondes si l'Explorateur démarre.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static bool Show(string path)
    {
        if (ScanningNative.SHParseDisplayName(path, 0, out var item, 0, out _) < 0)
        {
            return false;
        }

        try
        {
            // Sans liste d'enfants, l'Explorateur ouvre le dossier parent et sélectionne l'élément.
            return ScanningNative.SHOpenFolderAndSelectItems(item, 0, 0, 0) >= 0;
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }
}
