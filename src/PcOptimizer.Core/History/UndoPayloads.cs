using System.Text.Json;

namespace PcOptimizer.Core.History;

/// <param name="EntryId">Identifiant d'inventaire de l'entrée de démarrage.</param>
/// <param name="RestoreEnabled">État à remettre.</param>
public sealed record StartupUndo(string EntryId, bool RestoreEnabled);

/// <param name="RestoreEnabled">État à remettre.</param>
public sealed record HibernationUndo(bool RestoreEnabled);

public sealed record MoveUndo(Guid JobId);

/// <summary>
/// Seul endroit où l'on écrit et relit <see cref="UndoToken.Payload"/>. Les services qui créent une entrée d'historique
/// annulable passent par ici. Un contenu illisible donne <c>null</c> : l'annulation n'est alors pas proposée.
/// </summary>
public static class UndoPayloads
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static UndoToken ForStartup(string entryId, bool restoreEnabled) =>
        new(UndoKind.StartupChange, JsonSerializer.Serialize(new StartupUndo(entryId, restoreEnabled), Options));

    public static UndoToken ForHibernation(bool restoreEnabled) =>
        new(UndoKind.Hibernation, JsonSerializer.Serialize(new HibernationUndo(restoreEnabled), Options));

    public static UndoToken ForMove(Guid jobId) =>
        new(UndoKind.MoveRollback, JsonSerializer.Serialize(new MoveUndo(jobId), Options));

    public static StartupUndo? ReadStartup(UndoToken token) =>
        Read<StartupUndo>(token, UndoKind.StartupChange) is { EntryId.Length: > 0 } undo ? undo : null;

    public static HibernationUndo? ReadHibernation(UndoToken token) => Read<HibernationUndo>(token, UndoKind.Hibernation);

    public static MoveUndo? ReadMove(UndoToken token) =>
        Read<MoveUndo>(token, UndoKind.MoveRollback) is { } undo && undo.JobId != Guid.Empty ? undo : null;

    public static bool IsReadable(UndoToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Kind switch
        {
            UndoKind.StartupChange => ReadStartup(token) is not null,
            UndoKind.Hibernation => ReadHibernation(token) is not null,
            UndoKind.MoveRollback => ReadMove(token) is not null,
            _ => false,
        };
    }

    private static T? Read<T>(UndoToken token, UndoKind kind)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Kind != kind)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(token.Payload, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
