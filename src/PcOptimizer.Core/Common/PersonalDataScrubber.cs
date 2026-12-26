using System.Text;
using System.Text.RegularExpressions;

namespace PcOptimizer.Core.Common;

/// <summary>
/// Seconde barrière des rapports : retire des textes libres (noms de programmes, mesures, résumés) le nom
/// d'utilisateur, le nom du PC, les emplacements et les identifiants. La première barrière reste la liste blanche
/// des champs exportés.
/// </summary>
public sealed partial class PersonalDataScrubber
{
    public const string UserMark = "[utilisateur]";
    public const string MachineMark = "[ce PC]";
    public const string PathMark = "[emplacement]";
    public const string IdentifierMark = "[identifiant]";

    /// <summary>
    /// Au-delà de cette longueur, un nom est assez distinctif pour être retiré même collé à un autre mot
    /// (« SyncJeanDupont ») ; en dessous, on ne remplace que le mot entier, sinon « Al » abîmerait « Alimentation ».
    /// </summary>
    private const int DistinctiveLength = 8;

    /// <summary>
    /// Mots du vocabulaire courant ou de nos propres phrases. Ils n'identifient personne, et les remplacer dans une
    /// phrase révélerait au contraire le nom du compte (« Il reste 4 [utilisateur] libres » pour un compte « Go »).
    /// </summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "administrateur", "administrator", "utilisateur", "user", "users", "pc", "ordinateur", "portable",
        "bureau", "maison", "home", "famille", "windows", "microsoft", "google", "chrome", "edge", "firefox", "steam",
        "epic", "opera", "brave", "office", "teams", "onedrive", "intel", "amd", "nvidia", "realtek", "samsung", "crucial", "kingston",
        "seagate", "toshiba", "disque", "disques", "dur", "classique", "lent", "rapide", "ssd", "hdd", "nvme", "sata",
        "usb", "ram", "raid", "mémoire", "processeur", "programme", "programmes", "démarrage", "fichier", "fichiers",
        "dossier", "libre", "libres", "pas", "les", "des", "une", "est", "que", "qui", "sur", "par", "pour", "avec",
        "sans", "dans", "son", "ses", "vos", "votre", "bon", "bien", "plein", "place", "mode", "test", "invité", "guest",
        "système", "system", "update", "service", "host", "marche", "menu", "neuf", "chaud", "jour", "jours",
    };

    private readonly IReadOnlyList<Term> _terms;
    private readonly IReadOnlyList<string> _paths;

    /// <param name="userName">Nom du compte Windows.</param>
    /// <param name="machineName">Nom du PC sur le réseau.</param>
    /// <param name="profilePaths">Dossiers de profil ; le nom de leur dernier dossier est aussi retiré.</param>
    /// <param name="otherNames">Autres noms à retirer, par exemple le nom complet affiché par Windows.</param>
    public PersonalDataScrubber(
        string? userName,
        string? machineName,
        IEnumerable<string>? profilePaths = null,
        IEnumerable<string>? otherNames = null)
    {
        _paths = [.. (profilePaths ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim().TrimEnd('\\', '/').Normalize())
            .Where(p => p.Length > 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => p.Length)];

        var names = new[] { userName }
            .Concat(otherNames ?? [])
            .Concat(_paths.Select(p => p[(p.LastIndexOfAny(['\\', '/']) + 1)..]))
            .Select(n => (Name: n, Mark: UserMark))
            .Append((Name: machineName, Mark: MachineMark));

        // Le plus long d'abord : « Jean Dupont » avant « Jean ».
        _terms = [.. names
            .Where(n => !string.IsNullOrWhiteSpace(n.Name))
            .Select(n => (Name: n.Name!.Trim().Normalize(), n.Mark))
            .DistinctBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Name.Length)
            .Select(n => new Term(n.Name, n.Mark))];
    }

    /// <summary>Pour un texte venu d'ailleurs (nom de programme, modèle…) : tous les noms sont retirés, même les mots courants.</summary>
    public string Scrub(string text) => Apply(text, keepCommonWords: false);

    /// <summary>
    /// Pour une phrase rédigée par l'application : un nom de compte qui est aussi un mot courant est laissé en place,
    /// car rien ne le distingue du mot.
    /// </summary>
    public string ScrubSentence(string text) => Apply(text, keepCommonWords: true);

    private string Apply(string text, bool keepCommonWords)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Forme composée : « É » peut être codé de deux façons et échapper à la comparaison.
        var result = Normalize(text);

        // Les emplacements d'abord, entiers : ils contiennent bien plus que le nom du compte.
        result = WindowsPathPattern().Replace(result, PathMark);
        foreach (var path in _paths)
        {
            result = result.Replace(path, PathMark, StringComparison.OrdinalIgnoreCase);
        }

        result = EmailPattern().Replace(result, IdentifierMark);
        result = IdentifierPattern().Replace(result, IdentifierMark);
        result = IpV6Pattern().Replace(result, IdentifierMark);
        foreach (var term in _terms.Where(t => !keepCommonWords || !t.IsCommonWord))
        {
            result = term.Pattern.Replace(result, term.Mark);
        }

        return result;
    }

    private static string Normalize(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Texte mal formé (demi-caractère) : on le répare plutôt que de le laisser passer sans contrôle.
            return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)).Normalize(NormalizationForm.FormC);
        }
    }

    /// <summary>Emplacement Windows ou réseau. Un nom de dossier peut contenir des espaces : on retire jusqu'au guillemet ou à la fin de ligne.</summary>
    [GeneratedRegex("""(?:(?<![\p{L}\p{N}])[A-Za-z]:[\\/]|(?<![\\\p{L}\p{N}])\\\\)[^"<>|*\r\n]+""", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPathPattern();

    [GeneratedRegex(@"[\p{L}\p{N}._%+-]+@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    /// <summary>SID, GUID (souvent un identifiant d'installation) et adresse IPv4.</summary>
    [GeneratedRegex(
        @"S-1-\d+(?:-\d+)+"
        + @"|\{?(?<![0-9A-Fa-f])[0-9A-Fa-f]{8}-(?:[0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}(?![0-9A-Fa-f])\}?"
        + @"|(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])",
        RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    /// <summary>Adresse IPv6 : au moins trois séparateurs, pour ne pas confondre avec une heure.</summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}:])(?:[0-9A-Fa-f]{0,4}:){3,7}[0-9A-Fa-f]{0,4}(?:%\w+)?(?![\p{L}\p{N}:])", RegexOptions.CultureInvariant)]
    private static partial Regex IpV6Pattern();

    private sealed class Term
    {
        public Term(string name, string mark)
        {
            Mark = mark;
            IsCommonWord = name.Length < 3 || CommonWords.Contains(name);
            var escaped = Regex.Escape(name);
            var pattern = name.Length >= DistinctiveLength && !IsCommonWord
                ? escaped
                : $@"(?<![\p{{L}}\p{{N}}]){escaped}(?![\p{{L}}\p{{N}}])";
            Pattern = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public Regex Pattern { get; }

        public string Mark { get; }

        public bool IsCommonWord { get; }
    }
}
