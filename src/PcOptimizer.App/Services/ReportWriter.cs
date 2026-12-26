using System.IO;
using System.Text;

namespace PcOptimizer.App.Services;

/// <summary>Enregistre un rapport sans jamais remplacer un fichier existant : « rapport (2).html » si le nom est pris.</summary>
public static class ReportWriter
{
    private const int MaxAttempts = 1000;

    /// <returns>Emplacement réellement utilisé.</returns>
    public static async Task<string> WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = CreateNew(path);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
        await writer.FlushAsync(cancellationToken);
        return stream.Name;
    }

    private static FileStream CreateNew(string path)
    {
        var directory = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var candidate = path;
        for (var i = 2; ; i++)
        {
            try
            {
                return new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, useAsync: true);
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && i <= MaxAttempts && Path.Exists(candidate))
            {
                candidate = Path.Join(directory, $"{name} ({i}){extension}");
            }
        }
    }
}
