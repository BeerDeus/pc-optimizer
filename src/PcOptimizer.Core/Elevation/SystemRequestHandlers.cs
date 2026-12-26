using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Elevation;

public sealed class RestorePointHandler(RestorePointCreator creator) : IElevatedRequestHandler
{
    public bool CanHandle(ElevatedRequest request) => request is CreateRestorePointRequest;

    public Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new(null, "Création du point de restauration"));
        return Task.FromResult(creator.Create(cancellationToken));
    }
}

public sealed class HibernationHandler(ISystemCommandRunner commands, IHibernationProbe probe) : IElevatedRequestHandler
{
    public bool CanHandle(ElevatedRequest request) => request is SetHibernationRequest;

    public async Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var enable = ((SetHibernationRequest)request).Enabled;
        progress?.Report(new(null, enable ? "Activation de la mise en veille prolongée" : "Désactivation de la mise en veille prolongée"));
        int code;
        try
        {
            code = await commands.RunAsync(
                enable ? SystemCommand.HibernationOn : SystemCommand.HibernationOff, null, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            return new() { Status = ElevatedStatus.Failed, Message = "L'outil de Windows n'a pas pu être lancé. " + e.Message };
        }

        if (code != 0)
        {
            return new()
            {
                Status = ElevatedStatus.Failed,
                Message = enable
                    ? "Windows a refusé : ce PC ou ses réglages ne permettent pas la mise en veille prolongée."
                    : $"Windows a refusé ce changement (code {code}).",
            };
        }

        bool? verified = probe.Read().IsEnabled is { } state ? state == enable : null;
        return new() { Status = ElevatedStatus.Succeeded, ProcessedCount = 1, IsVerified = verified };
    }
}

/// <summary>Mesure et nettoyage des catégories système. Toutes les cibles sont recalculées ici.</summary>
public sealed class SystemCleanupHandler(
    CleanupEngine engine, WindowsUpdateCleaner updates, WindowsOldCleaner windowsOld, ComponentStoreCleaner components)
    : IElevatedRequestHandler
{
    public bool CanHandle(ElevatedRequest request) =>
        request is AnalyzeSystemCleanupRequest
        || (request is CleanSystemCategoryRequest clean && ElevatedCategories.Allowed.Contains(clean.Category));

    public async Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (request is not CleanSystemCategoryRequest clean)
        {
            return await AnalyzeAsync(progress, cancellationToken).ConfigureAwait(false);
        }

        var message = "Nettoyage : " + CleanupCatalog.Get(clean.Category).Name;
        progress?.Report(new(null, message));
        void Step(CleanupStep step) =>
            progress?.Report(new(null, $"{message} ({Format.Size(step.Bytes)})", step.CurrentPath));

        return clean.Category switch
        {
            CleanupCategoryId.WindowsTemp => CategoryMeasurements.ToResponse(
                clean.Category, engine.Clean(clean.Category, null, Step, cancellationToken)),
            CleanupCategoryId.WindowsUpdateCache => updates.Clean(Step, cancellationToken),
            CleanupCategoryId.WindowsOld => windowsOld.Clean(clean.AcknowledgedPersonalFiles, Step, cancellationToken),
            CleanupCategoryId.ComponentStore => await components.CleanAsync(
                fraction => progress?.Report(new(fraction, message)), cancellationToken).ConfigureAwait(false),
            _ => new() { Status = ElevatedStatus.Failed, Message = "Cette catégorie ne peut pas être nettoyée ici." },
        };
    }

    private async Task<ElevatedResponse> AnalyzeAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        var results = new Dictionary<CleanupCategoryId, CategoryMeasurement>();
        var categories = CleanupCatalog.All.Where(c => ElevatedCategories.Allowed.Contains(c.Id)).ToList();
        for (var i = 0; i < categories.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var category = categories[i];
            var fraction = (double)i / categories.Count;
            var message = "Mesure : " + category.Name;
            progress?.Report(new(fraction, message));
            void Step(CleanupStep step) => progress?.Report(new(fraction, message, step.CurrentPath));
            try
            {
                results[category.Id] = category.Id switch
                {
                    CleanupCategoryId.WindowsTemp => CategoryMeasurements.From(engine.Measure(category.Id, null, Step, cancellationToken)),
                    CleanupCategoryId.WindowsUpdateCache => updates.Measure(Step, cancellationToken),
                    CleanupCategoryId.WindowsOld => windowsOld.Measure(Step, cancellationToken),
                    _ => await components.MeasureAsync(cancellationToken).ConfigureAwait(false),
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Une catégorie illisible ne doit pas faire perdre la mesure des autres.
                results[category.Id] = new() { Note = "Windows a refusé cette mesure." };
            }
        }

        return new()
        {
            Status = results.Values.Any(m => m.Bytes is null) ? ElevatedStatus.Partial : ElevatedStatus.Succeeded,
            CategorySizes = results.ToDictionary(r => r.Key, r => r.Value.Bytes),
            CategoryMeasurements = results,
        };
    }
}
