using System.Globalization;
using System.Text.RegularExpressions;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Core.Cleaning;

/// <summary>Estimation publiée par DISM.</summary>
/// <param name="ReclaimableBytes">Majorant : sauvegardes, fonctionnalités désactivées et cache. <c>null</c> = non lu.</param>
/// <param name="IsCleanupRecommended"><c>null</c> = non lu.</param>
public sealed record ComponentStoreAnalysis(long? ReclaimableBytes, bool? IsCleanupRecommended);

/// <summary>Lecture de la sortie de DISM, en français ou en anglais, accents abîmés compris. Dans le doute : <c>null</c>.</summary>
public static partial class DismOutput
{
    /// <summary>« [====  20.0%  ] » → 0,2.</summary>
    public static double? Progress(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var match = ProgressPattern().Match(line);
        return match.Success && TryNumber(match.Groups[1].Value, out var percent) && percent <= 100 ? percent / 100 : null;
    }

    public static ComponentStoreAnalysis Analyze(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        long? backups = null;
        long? cache = null;
        bool? recommended = null;
        foreach (var line in lines)
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator < 0)
            {
                continue;
            }

            var label = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (BackupsLabel().IsMatch(label))
            {
                backups = Size(value);
            }
            else if (CacheLabel().IsMatch(label))
            {
                cache = Size(value);
            }
            else if (RecommendedLabel().IsMatch(label))
            {
                recommended = value.ToUpperInvariant() switch
                {
                    "YES" or "OUI" => true,
                    "NO" or "NON" => false,
                    _ => null,
                };
            }
        }

        return new(backups + cache, recommended);
    }

    private static long? Size(string text)
    {
        var match = SizePattern().Match(text);
        if (!match.Success || !TryNumber(match.Groups[1].Value, out var number))
        {
            return null;
        }

        var factor = match.Groups[2].Value.ToUpperInvariant() switch
        {
            "" => 1d,
            "K" => 1024d,
            "M" => 1024d * 1024,
            "G" => 1024d * 1024 * 1024,
            _ => 1024d * 1024 * 1024 * 1024,
        };
        return (long)(number * factor);
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    [GeneratedRegex(@"(\d{1,3}(?:[.,]\d+)?)\s*%")]
    private static partial Regex ProgressPattern();

    // Ancré : « 1 234,5 Go » ou un format inattendu donne « inconnu » plutôt qu'un nombre tronqué.
    [GeneratedRegex(@"^(\d+(?:[.,]\d+)?)\s*([KMGT]?)(?:B|o|bytes|octets)$", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"^(Backups and Disabled Features|Sauvegardes et fonctionnalit\S{1,3}s? d\S{1,3}sactiv\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupsLabel();

    [GeneratedRegex(@"^(Cache and Temporary Data|Cache et donn\S+ temporaires)$", RegexOptions.IgnoreCase)]
    private static partial Regex CacheLabel();

    [GeneratedRegex(@"^(Component Store Cleanup Recommended|Nettoyage du magasin de composants recommand\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RecommendedLabel();
}

/// <summary>Magasin de composants, uniquement par l'outil officiel DISM.</summary>
public sealed class ComponentStoreCleaner(ISystemCommandRunner commands, IUpdateActivityReader updates)
{
    private const int Success = 0;
    private const int SuccessRebootRequired = 3010;

    public async Task<CategoryMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        int code;
        try
        {
            code = await commands.RunAsync(SystemCommand.AnalyzeComponentStore, lines.Add, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return new() { Note = "Windows n'a pas pu estimer cette taille." };
        }

        if (code != Success)
        {
            return new() { Note = "Windows n'a pas pu estimer cette taille." };
        }

        var analysis = DismOutput.Analyze(lines);
        var blocked = WindowsUpdateCleaner.BlockingReason(updates.Read());
        if (analysis.IsCleanupRecommended == false)
        {
            return new() { Bytes = 0, IsBlocked = blocked is not null, Note = "Windows indique qu'aucun nettoyage n'est nécessaire." };
        }

        return new()
        {
            Bytes = analysis.ReclaimableBytes,
            IsBlocked = blocked is not null,
            Note = blocked ?? (analysis.ReclaimableBytes is null
                ? null
                : "Estimation maximale donnée par Windows : le gain réel est souvent plus faible."),
        };
    }

    public async Task<ElevatedResponse> CleanAsync(Action<double?>? progress, CancellationToken cancellationToken)
    {
        if (WindowsUpdateCleaner.BlockingReason(updates.Read()) is { } reason)
        {
            return new() { Status = ElevatedStatus.Failed, Message = reason };
        }

        int code;
        try
        {
            code = await commands.RunAsync(
                SystemCommand.CleanComponentStore,
                line =>
                {
                    if (DismOutput.Progress(line) is { } fraction)
                    {
                        progress?.Invoke(fraction);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new()
            {
                Status = ElevatedStatus.Cancelled,
                Message = "Le nettoyage des anciennes mises à jour a été interrompu. Windows peut encore terminer l'étape en cours "
                    + "en arrière-plan ; ce qui a déjà été retiré ne revient pas.",
            };
        }
        catch (IOException e)
        {
            return new() { Status = ElevatedStatus.Failed, Message = "L'outil de Windows n'a pas pu être lancé. " + e.Message };
        }

        return code switch
        {
            // FreedBytes reste inconnu : DISM ne le publie pas. L'espace libre avant et après le montre.
            Success => new() { Status = ElevatedStatus.Succeeded, ProcessedCount = 1, IsVerified = true },
            SuccessRebootRequired => new()
            {
                Status = ElevatedStatus.Succeeded,
                ProcessedCount = 1,
                IsVerified = true,
                Message = "Redémarrez votre PC pour terminer le nettoyage des anciennes mises à jour.",
            },
            _ => new()
            {
                Status = ElevatedStatus.Failed,
                Message = $"Windows n'a pas pu terminer le nettoyage des anciennes mises à jour (code 0x{code:X8}).",
            },
        };
    }
}
