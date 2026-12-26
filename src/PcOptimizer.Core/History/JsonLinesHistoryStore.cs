using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace PcOptimizer.Core.History;

/// <summary>
/// Historique en ajout seul : une ligne JSON par événement. Une coupure de courant n'abîme au pire que la dernière ligne.
/// Une entrée ajoutée avec un identifiant déjà connu remplace la précédente à la lecture.
/// </summary>
public sealed class JsonLinesHistoryStore : IHistoryStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Un verrou par fichier : deux instances sur le même historique ne se gênent pas.</summary>
    private static readonly ConcurrentDictionary<string, Lock> Gates = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _gate;
    private readonly string _path;

    public JsonLinesHistoryStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _gate = Gates.GetOrAdd(_path, _ => new Lock());
    }

    public void Append(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Write(new Line { Entry = entry });
    }

    public void MarkUndone(Guid id, DateTimeOffset date) => Write(new Line { Undone = new UndoneMark(id, date) });

    /// <exception cref="IOException">Le fichier existe mais ne peut pas être lu : mieux vaut le dire que montrer un historique vide.</exception>
    public IReadOnlyList<HistoryEntry> Load()
    {
        var entries = new Dictionary<Guid, (HistoryEntry Entry, int Order)>();
        var undone = new Dictionary<Guid, DateTimeOffset>();
        var order = 0;
        foreach (var text in ReadLines())
        {
            var line = Parse(text);
            if (line?.Entry is { } entry)
            {
                entries[entry.Id] = (entry, order++);
            }
            else if (line?.Undone is { } mark)
            {
                undone[mark.Id] = mark.Date;
            }
        }

        // À date égale, le dernier ajouté est le plus récent.
        return
        [
            .. entries.Values
                .OrderByDescending(e => e.Entry.Date)
                .ThenByDescending(e => e.Order)
                .Select(e => undone.TryGetValue(e.Entry.Id, out var date) ? e.Entry with { UndoneAt = date } : e.Entry),
        ];
    }

    private static Line? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Line>(text, Options);
        }
        catch (JsonException)
        {
            // Ligne tronquée par une coupure ou écrite par une version plus récente : ignorée, les autres restent lisibles.
            return null;
        }
    }

    private List<string> ReadLines()
    {
        lock (_gate)
        {
            try
            {
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var lines = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    lines.Add(line);
                }

                return lines;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
        }
    }

    private void Write(Line line)
    {
        // Le JSON compact échappe les sauts de ligne : une ligne du fichier est toujours un événement entier.
        var content = JsonSerializer.SerializeToUtf8Bytes(line, Options);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            var needsNewLine = false;
            if (stream.Length > 0)
            {
                stream.Seek(-1, SeekOrigin.End);
                needsNewLine = stream.ReadByte() != '\n';
            }

            stream.Seek(0, SeekOrigin.End);
            byte[] bytes = needsNewLine ? [(byte)'\n', .. content, (byte)'\n'] : [.. content, (byte)'\n'];
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }

    private sealed record Line
    {
        public HistoryEntry? Entry { get; init; }

        public UndoneMark? Undone { get; init; }
    }

    private sealed record UndoneMark(Guid Id, DateTimeOffset Date);
}
