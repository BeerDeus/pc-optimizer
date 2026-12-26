using System.Text.Json;

namespace PcOptimizer.Core.History;

/// <param name="EntryId">Identifiant d'inventaire de l'entrée de démarrage.</param>
/// <param name="RestoreEnabled">État à remettre.</param>
public sealed record StartupUndo(string EntryId, bool RestoreEnabled);

/// <summary>
/// Format de <see cref="UndoToken.Payload"/> pour chaque action annulable. Un contenu illisible donne <c>null</c> :
/// l'annulation n'est alors pas proposée, plutôt que devinée.
/// <list type="bullet">
/// <item>Démarrage : JSON { entryId, restoreEnabled }.</item>
/// <item>Mise en veille prolongée : « on » ou « off », l'état à remettre.</item>
/// <item>Déplacement : l'identifiant du déplacement.</item>
/// </list>
/// </summary>
public static class UndoPayloads
{
    private const string On = "on";
    private const string Off = "off";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static UndoToken ForStartup(string entryId, bool restoreEnabled) =>
        new(UndoKind.StartupChange, JsonSerializer.Serialize(new StartupUndo(entryId, restoreEnabled), Options));

    public static UndoToken ForHibernation(bool restoreEnabled) => new(UndoKind.Hibernation, restoreEnabled ? On : Off);

    public static UndoToken ForMove(Guid jobId) => new(UndoKind.MoveRollback, jobId.ToString("D"));

    public static StartupUndo? ReadStartup(UndoToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Kind != UndoKind.StartupChange)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StartupUndo>(token.Payload, Options) is { EntryId.Length: > 0 } undo ? undo : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>État à remettre.</summary>
    public static bool? ReadHibernation(UndoToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token switch
        {
            { Kind: UndoKind.Hibernation, Payload: On } => true,
            { Kind: UndoKind.Hibernation, Payload: Off } => false,
            _ => null,
        };
    }

    /// <summary>Identifiant du déplacement à défaire.</summary>
    public static Guid? ReadMove(UndoToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Kind == UndoKind.MoveRollback && Guid.TryParse(token.Payload, out var id) && id != Guid.Empty ? id : null;
    }

    public static bool IsReadable(UndoToken token) =>
        ReadStartup(token) is not null || ReadHibernation(token) is not null || ReadMove(token) is not null;
}
