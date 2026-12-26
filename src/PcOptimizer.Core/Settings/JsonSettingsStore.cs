using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcOptimizer.Core.Settings;

/// <summary>Réglages dans un petit fichier JSON, remplacé d'un seul coup : jamais de fichier à moitié écrit.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly Lock _gate = new();
    private readonly string _path;

    public JsonSettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(_path), Options);
                return SettingsLimits.Normalize(settings ?? new AppSettings());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Fichier absent, illisible ou abîmé : des réglages ne valent pas un blocage au lancement.
                return new AppSettings();
            }
        }
    }

    /// <exception cref="IOException">Écriture impossible ; les anciens réglages sont intacts.</exception>
    /// <exception cref="UnauthorizedAccessException">Écriture refusée ; les anciens réglages sont intacts.</exception>
    public void Save(AppSettings settings)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(SettingsLimits.Normalize(settings), Options);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(content);
                    stream.Flush(flushToDisk: true);
                }

                Replace(temporary);
            }
            catch
            {
                DeleteTemporary(temporary);
                throw;
            }
        }
    }

    private void Replace(string temporary)
    {
        const int attempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, _path, overwrite: true);
                return;
            }
            catch (Exception exception) when (attempt < attempts && (exception is IOException or UnauthorizedAccessException))
            {
                // Un antivirus peut tenir un fichier neuf ouvert un court instant.
                Thread.Sleep(15 * attempt);
            }
        }
    }

    private static void DeleteTemporary(string temporary)
    {
        try
        {
            File.Delete(temporary);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // L'erreur d'origine est plus utile que celle-ci ; il reste au pire un petit fichier .tmp à nous.
        }
    }
}
