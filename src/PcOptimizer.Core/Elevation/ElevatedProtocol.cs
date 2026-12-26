using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Elevation;

/// <summary>Message reçu invalide : la session s'arrête, rien n'est interprété « au mieux ».</summary>
public sealed class ElevatedProtocolException(string message, Exception? inner = null) : IOException(message, inner);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(BatchMessage), "batch")]
[JsonDerivedType(typeof(CancelMessage), "cancel")]
internal abstract record ClientMessage;

internal sealed record BatchMessage(int Version, IReadOnlyList<ElevatedRequest> Requests) : ClientMessage;

internal sealed record CancelMessage : ClientMessage;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(StartedMessage), "started")]
[JsonDerivedType(typeof(ProgressMessage), "progress")]
[JsonDerivedType(typeof(ResponseMessage), "response")]
[JsonDerivedType(typeof(AliveMessage), "alive")]
[JsonDerivedType(typeof(RejectedMessage), "rejected")]
[JsonDerivedType(typeof(DoneMessage), "done")]
internal abstract record WorkerMessage;

internal sealed record HelloMessage(int Version) : WorkerMessage;

/// <summary>Envoyé avant d'agir : permet de savoir quelle demande était en cours si le processus disparaît.</summary>
internal sealed record StartedMessage(int Index) : WorkerMessage;

internal sealed record ProgressMessage(int Index, double? Fraction, string Message, string? Detail) : WorkerMessage;

internal sealed record ResponseMessage(int Index, ElevatedResponse Response) : WorkerMessage;

internal sealed record AliveMessage : WorkerMessage;

internal sealed record RejectedMessage(string Reason) : WorkerMessage;

internal sealed record DoneMessage : WorkerMessage;

/// <summary>
/// Messages JSON précédés de leur longueur (4 octets, petit-boutiste). Tout champ inconnu, valeur manquante,
/// longueur anormale ou message tronqué met fin à la session.
/// </summary>
internal static class ElevatedProtocol
{
    public const int Version = 1;
    public const int MaxClientMessage = 64 * 1024;
    public const int MaxWorkerMessage = 1024 * 1024;
    public const int MaxRequests = 16;
    public const int MaxEntryIdLength = 2048;

    private const int MaxIssues = 100;
    private const int MaxTextLength = 1000;

    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,

        // Les valeurs absentes sont écrites « null » : la lecture stricte refuse tout champ manquant.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new StrictEnumConverterFactory() },
    };

    public static byte[] Encode<T>(T message, int limit)
        where T : class
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Options);
        if (body.Length > limit)
        {
            throw new ElevatedProtocolException("Message trop volumineux.");
        }

        var frame = new byte[sizeof(int) + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, sizeof(int));
        return frame;
    }

    /// <returns><c>null</c> si l'autre côté a fermé proprement, entre deux messages.</returns>
    /// <exception cref="ElevatedProtocolException">Message invalide.</exception>
    public static async Task<T?> ReadAsync<T>(Stream stream, int limit, CancellationToken cancellationToken)
        where T : class
    {
        var header = new byte[sizeof(int)];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < header.Length)
        {
            throw new ElevatedProtocolException("Message tronqué.");
        }

        // Contrôlé avant toute allocation.
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > limit)
        {
            throw new ElevatedProtocolException("Longueur de message refusée.");
        }

        var body = new byte[length];
        if (await stream.ReadAtLeastAsync(body, length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < length)
        {
            throw new ElevatedProtocolException("Message tronqué.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body, Options) ?? throw new ElevatedProtocolException("Message vide.");
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new ElevatedProtocolException("Message inconnu ou mal formé.", e);
        }
    }

    /// <summary>Second contrôle, après la lecture stricte du JSON.</summary>
    /// <returns>Raison du refus, ou <c>null</c> si le lot est acceptable.</returns>
    public static string? FindProblem(IReadOnlyList<ElevatedRequest> requests)
    {
        if (requests.Count is 0 or > MaxRequests)
        {
            return "Nombre de demandes refusé.";
        }

        return requests.Select(FindProblem).FirstOrDefault(p => p is not null);
    }

    /// <summary>Borne une réponse pour qu'elle tienne toujours dans un message.</summary>
    public static ElevatedResponse Bound(ElevatedResponse response) => response with
    {
        Message = Shorten(response.Message),
        Issues = response.Issues.Count <= MaxIssues && response.Issues.All(i => i.Item.Length + i.Reason.Length <= MaxTextLength)
            ? response.Issues
            : [.. response.Issues.Take(MaxIssues).Select(i => new ActionIssue(Shorten(i.Item)!, Shorten(i.Reason)!))],
    };

    public static string? Shorten(string? text) =>
        text is { Length: > MaxTextLength } ? string.Concat(text.AsSpan(0, MaxTextLength), "…") : text;

    private static string? FindProblem(ElevatedRequest? request) => request switch
    {
        CreateRestorePointRequest or AnalyzeSystemCleanupRequest or SetHibernationRequest or ReadDeepDiagnosticsRequest => null,
        CleanSystemCategoryRequest clean when !ElevatedCategories.Allowed.Contains(clean.Category) =>
            "Cette catégorie ne peut pas être nettoyée en administrateur.",
        CleanSystemCategoryRequest { AcknowledgedPersonalFiles: < 0 } => "Demande mal formée.",
        CleanSystemCategoryRequest => null,
        SetMachineStartupEntryRequest startup when startup.EntryId.Length is 0 or > MaxEntryIdLength
            || startup.EntryId.Any(char.IsControl) => "Identifiant de démarrage refusé.",
        SetMachineStartupEntryRequest => null,
        _ => "Demande inconnue.",
    };
}
