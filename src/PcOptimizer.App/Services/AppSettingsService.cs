using System.IO;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Settings;

namespace PcOptimizer.App.Services;

/// <summary>Réglages en cours, partagés par les écrans et enregistrés à chaque changement.</summary>
public sealed class AppSettingsService(ISettingsStore store, ILocalLog log)
{
    public event EventHandler? Changed;

    public AppSettings Current { get; private set; } = store.Load();

    /// <returns>Faux si l'enregistrement a échoué ; le réglage s'applique quand même jusqu'à la fermeture.</returns>
    public bool Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var updated = change(Current);
        if (updated == Current)
        {
            return true;
        }

        Current = updated;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            store.Save(updated);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Error("Enregistrement des paramètres", e);
            return false;
        }
    }
}
