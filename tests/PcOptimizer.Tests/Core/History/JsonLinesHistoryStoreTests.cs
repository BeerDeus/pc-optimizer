using System.IO;
using System.Text;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.History;

namespace PcOptimizer.Tests.Core.History;

public sealed class JsonLinesHistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(1));

    private readonly CoreTempFolder _folder = new();
    private readonly JsonLinesHistoryStore _store;

    public JsonLinesHistoryStoreTests() => _store = new(FilePath);

    private string FilePath => _folder.File("historique.jsonl");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Sans_fichier_ni_dossier_l_historique_est_vide()
    {
        Assert.Empty(_store.Load());
        Assert.Empty(new JsonLinesHistoryStore(Path.Combine(_folder.Root, "x", "y.jsonl")).Load());
    }

    [Fact]
    public void Une_entree_complete_est_relue_a_l_identique()
    {
        var entry = Entries.Create("Déplacer « Été »\nsur 2 lignes", HistoryKind.Move, ActionOutcome.Partial, Day, 123) with
        {
            Issues = [new(@"C:\a", "verrouillé")],
            Undo = UndoPayloads.ForMove(Guid.NewGuid()),
            FreeBefore = new Dictionary<string, long> { [@"C:\"] = 1 },
            FreeAfter = new Dictionary<string, long> { [@"C:\"] = 2 },
        };
        _store.Append(entry);
        var read = Assert.Single(new JsonLinesHistoryStore(FilePath).Load());
        Assert.Equal(entry.Issues, read.Issues);
        Assert.Equal(entry.FreeBefore, read.FreeBefore);
        Assert.Equal(entry.FreeAfter, read.FreeAfter);
        Assert.Equal(entry, read with { Issues = entry.Issues, FreeBefore = entry.FreeBefore, FreeAfter = entry.FreeAfter });
        Assert.Single(File.ReadAllLines(FilePath));
    }

    [Fact]
    public void L_ordre_va_du_plus_recent_au_plus_ancien_et_le_dernier_ajoute_gagne_a_date_egale()
    {
        _store.Append(Entries.Create("b", date: Day.AddDays(1)));
        _store.Append(Entries.Create("a", date: Day));
        _store.Append(Entries.Create("c", date: Day.AddDays(2)));
        _store.Append(Entries.Create("c2", date: Day.AddDays(2)));
        Assert.Equal(["c2", "c", "b", "a"], _store.Load().Select(e => e.Title));
    }

    [Fact]
    public void L_annulation_est_une_ligne_ajoutee_sans_reecrire_les_autres()
    {
        var entry = Entries.Create();
        _store.Append(entry);
        _store.Append(Entries.Create("autre"));
        var before = File.ReadAllText(FilePath);
        _store.MarkUndone(entry.Id, Day);
        _store.MarkUndone(Guid.NewGuid(), Day);
        Assert.StartsWith(before, File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.Equal([null, Day], _store.Load().OrderBy(e => e.Id == entry.Id).Select(e => e.UndoneAt));
    }

    [Fact]
    public void Une_entree_reecrite_sous_le_meme_identifiant_remplace_la_premiere()
    {
        var entry = Entries.Create("avant");
        _store.Append(entry);
        _store.Append(entry with { Title = "après" });
        Assert.Equal("après", Assert.Single(_store.Load()).Title);
    }

    [Theory]
    [InlineData("n'importe quoi")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("{\"entry\":{\"id\":\"x\"}}")]
    [InlineData("{\"entry\":{\"id\":\"6f9619ff-8b86-d011-b42d-00c04fc964ff\",\"date\":\"2026-03-01T09:00:00+01:00\",\"kind\":\"cleanup\",\"title\":null,\"summary\":\"s\",\"outcome\":\"succeeded\"}}")]
    [InlineData("{\"entry\":{\"id\":\"6f9619ff-8b86-d011-b42d-00c04fc964ff\",\"date\":\"2026-03-01T09:00:00+01:00\",\"kind\":\"voyage\",\"title\":\"t\",\"summary\":\"s\",\"outcome\":\"succeeded\"}}")]
    [InlineData("{\"undone\":{\"date\":\"2026-03-01T09:00:00+01:00\"}}")]
    [InlineData("\0\0\0\0")]
    public void Une_ligne_abimee_est_ignoree_et_les_autres_restent(string line)
    {
        _store.Append(Entries.Create("avant"));
        File.AppendAllText(FilePath, line + "\n");
        _store.Append(Entries.Create("après"));
        Assert.Equal(["après", "avant"], _store.Load().Select(e => e.Title));
    }

    [Fact]
    public void Une_derniere_ligne_coupee_a_n_importe_quel_octet_ne_contamine_pas_l_ajout_suivant()
    {
        _store.Append(Entries.Create("première"));
        var first = File.ReadAllBytes(FilePath);
        _store.Append(Entries.Create("coupée é"));
        var both = File.ReadAllBytes(FilePath);
        for (var length = first.Length; length < both.Length; length++)
        {
            File.WriteAllBytes(FilePath, both[..length]);
            _store.Append(Entries.Create("suivante"));
            var titles = _store.Load().Select(e => e.Title).ToList();
            Assert.Contains("première", titles);
            Assert.Contains("suivante", titles);

            // Seul le saut de ligne final manquait : l'entrée était complète, elle doit être conservée.
            Assert.Equal(length == both.Length - 1, titles.Contains("coupée é"));
        }
    }

    [Fact]
    public async Task Des_ajouts_simultanes_depuis_plusieurs_instances_sont_tous_conserves()
    {
        var other = new JsonLinesHistoryStore(FilePath);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() =>
        {
            (i % 2 == 0 ? _store : other).Append(Entries.Create($"n{i}"));
            _ = _store.Load();
        })));
        Assert.Equal(100, _store.Load().Select(e => e.Title).Distinct().Count());
    }

    [Fact]
    public void Un_fichier_illisible_est_signale_au_lieu_de_paraitre_vide()
    {
        Directory.CreateDirectory(FilePath);
        var exception = Record.Exception(() => _store.Load());
        Assert.True(exception is IOException or UnauthorizedAccessException, exception?.ToString());
    }

    [Fact]
    public void Un_fichier_modifie_par_un_editeur_avec_marque_utf8_reste_lisible()
    {
        _store.Append(Entries.Create("é"));
        File.WriteAllText(FilePath, File.ReadAllText(FilePath).Replace("\n", "\r\n", StringComparison.Ordinal), new UTF8Encoding(true));
        _store.Append(Entries.Create("f"));
        Assert.Equal(2, _store.Load().Count);
    }
}
