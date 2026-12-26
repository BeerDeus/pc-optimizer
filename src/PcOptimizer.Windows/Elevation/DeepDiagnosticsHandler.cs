using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Windows.Diagnostics;

namespace PcOptimizer.Windows.Elevation;

/// <summary>Lecture seule des compteurs de disque et de la température réservés aux administrateurs.</summary>
public sealed class DeepDiagnosticsHandler(DeepDiagnosticsReader reader) : IElevatedRequestHandler
{
    public bool CanHandle(ElevatedRequest request) => request is ReadDeepDiagnosticsRequest;

    public async Task<ElevatedResponse> HandleAsync(
        ElevatedRequest request, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new OperationProgress(null, "Lecture détaillée des disques"));
        var result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new ElevatedResponse { Status = ElevatedStatus.Succeeded, DeepDiagnostics = result };
    }
}
