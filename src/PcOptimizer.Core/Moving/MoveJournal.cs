using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcOptimizer.Core.Actions;

namespace PcOptimizer.Core.Moving;

/// <summary>
/// Événements du journal. « …Intent » est écrit AVANT l'effet, « …Done » après : au redémarrage, une intention sans
/// suite signifie « peut-être fait », et le moteur regarde le disque pour trancher.
/// Ne jamais renommer une valeur : des journaux existent chez les utilisateurs.
/// </summary>
internal enum MoveEvent
{
    Planned,
    ContainerIntent,
    ContainerDone,
    TreeIntent,
    ManifestExtended,
    CopyIntent,
    CopyDone,
    CopyDiscardIntent,
    FileVanished,
    Verified,
    PromoteIntent,
    PromoteDone,
    ContainerRemoveIntent,
    KnownFolderIntent,
    KnownFolderDone,
    OriginalRenameIntent,
    OriginalRenameDone,
    LinkIntent,
    LinkDone,
    Switched,
    DeletionStarted,
    DeleteIntent,
    DeleteDone,
    OriginalKept,
    DirectoriesDeleteIntent,
    Completed,
    RollbackStarted,
    KnownFolderRestoreIntent,
    KnownFolderRestoreDone,
    LinkRemoveIntent,
    LinkRemoveDone,
    OriginalRestoreIntent,
    OriginalRestoreDone,
    CopyDeleteIntent,
    CopyDeleteDone,
    CopyKept,
    CopyDirectoriesDeleteIntent,
    RolledBack,
    Noted,
    ClosingStarted,
    Closed,
    CopySetAside,
    CopyCleared,
    PromoteRepaired,
}

/// <summary>Une ligne du journal. Seuls les champs utiles à l'événement sont remplis.</summary>
internal sealed record MoveRecord(MoveEvent Event)
{
    public long Sequence { get; init; }

    public DateTimeOffset At { get; init; }

    public MovePlan? Plan { get; init; }

    /// <summary>Destination, nom choisi ou nouvel emplacement selon l'événement.</summary>
    public string? Path { get; init; }

    /// <summary>Emplacement précédent, à restaurer en cas de retour.</summary>
    public string? Previous { get; init; }

    public int? Index { get; init; }

    public IReadOnlyList<int>? Indexes { get; init; }

    public long? Size { get; init; }

    public DateTime? LastWriteUtc { get; init; }

    public FileFingerprint? Fingerprint { get; init; }

    public IReadOnlyList<ManifestFile>? Files { get; init; }

    public IReadOnlyList<string>? Directories { get; init; }

    public IReadOnlyList<string>? Links { get; init; }

    public bool? Promoted { get; init; }

    /// <summary>Clôture : l'ancien emplacement doit être remis en service, le nouveau étant perdu.</summary>
    public bool? Restoring { get; init; }

    /// <summary>Le fichier à supprimer était déjà absent : ce n'est peut-être pas nous qui l'avons supprimé.</summary>
    public bool? Absent { get; init; }

    public ActionIssue? Issue { get; init; }
}

/// <summary>Le journal est abîmé ailleurs que sur sa dernière ligne : plus rien ne doit être fait sur ce déplacement.</summary>
internal sealed class MoveJournalCorruptedException(string message, MovePlan? plan) : IOException(message)
{
    public MovePlan? Plan { get; } = plan;
}

/// <summary>Le journal n'a pas pu être écrit : le moteur s'arrête AVANT d'agir.</summary>
internal sealed class MoveJournalWriteException(Exception inner)
    : IOException("Le journal de sécurité n'a pas pu être écrit sur le disque.", inner);

/// <summary>Autre fenêtre de PC Optimizer déjà au travail sur ce déplacement.</summary>
public sealed class MoveJobBusyException()
    : IOException("Ce déplacement est déjà en cours, peut-être dans une autre fenêtre de PC Optimizer.");

/// <summary>Fichier journal ouvert en exclusivité.</summary>
public interface IMoveJournalFile : IDisposable
{
    byte[] ReadAll();

    /// <summary>Retire une fin de ligne incomplète laissée par une coupure.</summary>
    void Truncate(long length);

    /// <summary>Ajoute et force l'écriture physique avant de rendre la main. Puise dans la réserve si le disque est plein.</summary>
    void Append(ReadOnlySpan<byte> line);

    /// <summary>Rend l'espace gardé : le déplacement est terminé.</summary>
    void ReleaseReserve();
}

public interface IMoveJournalStorage
{
    IReadOnlyList<Guid> List();

    /// <summary>Lecture sans verrou, possible pendant qu'une autre instance écrit.</summary>
    byte[] Read(Guid job);

    bool IsInUse(Guid job);

    /// <param name="job">Nouveau déplacement.</param>
    /// <param name="reservedBytes">
    /// Espace gardé pour les lignes à venir. Un disque système plein, justement ce que l'utilisateur veut régler, ne doit
    /// pas empêcher de confirmer le déplacement qui le libérera.
    /// </param>
    /// <exception cref="MoveJobBusyException">Déjà ouvert ailleurs.</exception>
    IMoveJournalFile Create(Guid job, long reservedBytes);

    /// <exception cref="MoveJobBusyException">Déjà ouvert ailleurs.</exception>
    IMoveJournalFile Open(Guid job);

    /// <summary>
    /// Range un journal inutilisable dans un sous-dossier, sans le modifier ni rien écraser. Il n'est plus listé.
    /// </summary>
    /// <param name="job">Déplacement concerné.</param>
    /// <param name="isStillUnusable">Dernier contrôle, sous verrou : le contenu a pu changer depuis la simulation.</param>
    /// <returns>Nouvel emplacement, ou <c>null</c> si le contrôle a dit non.</returns>
    /// <exception cref="MoveJobBusyException">Ouvert ailleurs.</exception>
    string? Archive(Guid job, Func<byte[], bool> isStillUnusable);

    /// <summary>Un seul enregistrement de nouveau déplacement à la fois, toutes instances confondues.</summary>
    /// <exception cref="MoveJobBusyException">Déjà pris.</exception>
    IDisposable LockAdmission();
}

/// <summary>
/// Format : « JSON, tabulation, SHA-256, saut de ligne ». Chaque somme couvre aussi la précédente : une ligne
/// modifiée, retirée ou déplacée est détectée.
/// </summary>
internal static class MoveJournalCodec
{
    private const string Seed = "pcopt-move-1";

    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    internal sealed record Content(IReadOnlyList<MoveRecord> Records, long ValidLength, string Chain);

    public static byte[] Encode(MoveRecord record, ref string chain)
    {
        var json = JsonSerializer.Serialize(record, Options);
        chain = Checksum(chain, json);
        return Encoding.UTF8.GetBytes(json + '\t' + chain + '\n');
    }

    /// <exception cref="MoveJournalCorruptedException">Une ligne autre que la dernière est abîmée.</exception>
    public static Content Decode(ReadOnlySpan<byte> bytes, Guid job)
    {
        var records = new List<MoveRecord>();
        var chain = Seed;
        long valid = 0;
        while (bytes.Length > valid)
        {
            var rest = bytes[(int)valid..];
            var end = rest.IndexOf((byte)'\n');
            if (end < 0)
            {
                break;
            }

            if (TryDecode(rest[..end], chain, records.Count) is not var (record, sum) || !IsConsistent(record, job))
            {
                if (end + 1 == rest.Length)
                {
                    // Dernière ligne : écriture interrompue. Son effet n'avait pas commencé.
                    break;
                }

                throw new MoveJournalCorruptedException(
                    "Le journal de ce déplacement est abîmé. Par sécurité, plus aucun fichier n'est touché.",
                    records.Count > 0 ? records[0].Plan : null);
            }

            records.Add(record);
            chain = sum;
            valid += end + 1;
        }

        return new(records, valid, chain);
    }

    private static (MoveRecord Record, string Sum)? TryDecode(ReadOnlySpan<byte> line, string chain, int index)
    {
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(line);
            var tab = text.LastIndexOf('\t');
            if (tab < 0)
            {
                return null;
            }

            var json = text[..tab];
            var sum = Checksum(chain, json);
            return string.Equals(sum, text[(tab + 1)..], StringComparison.Ordinal)
                && JsonSerializer.Deserialize<MoveRecord>(json, Options) is { } record && record.Sequence == index
                ? (record, sum)
                : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or NotSupportedException)
        {
            // Ligne illisible : c'est exactement ce que l'appelant doit savoir.
            return null;
        }
    }

    private static bool IsConsistent(MoveRecord record, Guid job) =>
        (record.Sequence == 0) == (record.Event == MoveEvent.Planned)
        && (record.Sequence != 0 || record.Plan?.JobId == job);

    private static string Checksum(string chain, string json) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(chain + '\n' + json)));
}

/// <summary>Journal ouvert d'un déplacement, avec l'état qui en découle.</summary>
internal sealed class MoveJournal : IDisposable
{
    // Ce que la confirmation ou le retour écrit au pire : une intention par lot, un résultat expliqué par fichier.
    private const long ReserveBase = 256 * 1024;
    private const long ReservePerFile = 768;

    private readonly IMoveJournalFile _file;
    private readonly TimeProvider _time;
    private string _chain;
    private long _sequence;
    private bool _broken;

    private MoveJournal(IMoveJournalFile file, TimeProvider time, MoveJobState state, string chain, long sequence)
    {
        _file = file;
        _time = time;
        State = state;
        _chain = chain;
        _sequence = sequence;
    }

    public MoveJobState State { get; }

    public static MoveJournal Create(IMoveJournalStorage storage, MovePlan plan, TimeProvider time)
    {
        IMoveJournalFile file;
        try
        {
            file = storage.Create(plan.JobId, ReserveBase + (ReservePerFile * plan.Files.Count));
        }
        catch (Exception e) when (e is IOException and not MoveJobBusyException or UnauthorizedAccessException)
        {
            throw new MoveJournalWriteException(e);
        }

        try
        {
            var journal = new MoveJournal(file, time, new MoveJobState(), chain: "", sequence: 0);
            journal._chain = MoveJournalCodec.Decode([], plan.JobId).Chain;
            journal.Write(new MoveRecord(MoveEvent.Planned) { Plan = plan });
            return journal;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Verrouille, relit et, si besoin, retire la dernière ligne incomplète.</summary>
    public static MoveJournal Open(IMoveJournalStorage storage, Guid job, TimeProvider time)
    {
        var file = storage.Open(job);
        try
        {
            var bytes = file.ReadAll();
            var content = MoveJournalCodec.Decode(bytes, job);
            if (content.Records.Count == 0)
            {
                throw new MoveJournalCorruptedException("Le journal de ce déplacement est vide : rien n'avait commencé.", null);
            }

            if (content.ValidLength < bytes.Length)
            {
                try
                {
                    file.Truncate(content.ValidLength);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new MoveJournalWriteException(e);
                }
            }

            return new MoveJournal(file, time, MoveJobState.Replay(content.Records), content.Chain, content.Records.Count);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Rend la main seulement quand la ligne est physiquement sur le disque.</summary>
    public void Write(MoveRecord record)
    {
        if (_broken)
        {
            // La fin du fichier est peut-être incomplète : écrire à la suite l'abîmerait au milieu.
            throw new MoveJournalWriteException(new IOException("Une écriture précédente a échoué."));
        }

        record = record with { Sequence = _sequence, At = _time.GetUtcNow() };
        var chain = _chain;
        var line = MoveJournalCodec.Encode(record, ref chain);
        _broken = true;
        try
        {
            _file.Append(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MoveJournalWriteException(e);
        }

        _broken = false;
        _chain = chain;
        _sequence++;
        State.Apply(record);
        if (State.IsClosed)
        {
            _file.ReleaseReserve();
        }
    }

    public void Dispose() => _file.Dispose();
}
