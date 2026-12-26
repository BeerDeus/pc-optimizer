using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using static PcOptimizer.Tests.Core.Diagnostics.Snapshots;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class ReportExporterTests
{
    private const string User = "Zoé Lefèvre";
    private const string Machine = "DESKTOP-7QX2ZL";
    private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const string Ip = "192.168.1.42";
    private const string FullName = "Zoé Marie Lefèvre-Durand";

    /// <summary>Tout ce qu'un champ texte pourrait contenir de personnel. Le mot « Neutre » doit survivre.</summary>
    private const string Poison =
        $"Neutre {User} sur {Machine} {Sid} {Ip} {FullName} zoe@exemple.fr \"C:\\Users\\{User}\\Secret.exe\" \"\\\\{Machine}\\partage\"";

    /// <summary>Marqueur inconnu du nettoyeur : il ne peut disparaître que grâce à la liste blanche.</summary>
    private const string Forbidden = "CHAMP-INTERDIT";

    private static readonly string[] Traces =
        ["Zoé", "Lefèvre", "Durand", "7QX2ZL", "S-1-5", "192.168", "exemple.fr", "Secret", "partage", @"C:\Users", Forbidden];

    // Champs qui ne doivent jamais sortir, même « propres ».
    private static readonly HashSet<string> NeverExported =
        ["VolumeInfo.Label", "VolumeInfo.SerialNumber", "StartupEntry.Id", "StartupEntry.Command", "StartupEntry.ExecutablePath", "StartupEntry.ProtectedReason"];

    private static ReportExporter Exporter { get; } =
        new(new PersonalDataScrubber(User, Machine, [@"C:\Users\" + User], [FullName]));

    [Fact]
    public void Aucune_donnee_personnelle_ne_sort_quel_que_soit_le_champ_qui_la_contient()
    {
        var poisoned = new HashSet<string>();
        var snapshot = (DiagnosticSnapshot)Poisoned(typeof(DiagnosticSnapshot), poisoned)!;
        var verdict = (Verdict)Poisoned(typeof(Verdict), poisoned)!;

        // Garde-fou du test lui-même : la réflexion a bien atteint les champs sensibles.
        Assert.Superset(NeverExported, poisoned);
        Assert.Contains("OsInfo.Name", poisoned);
        Assert.Contains("ProcessUsage.DisplayName", poisoned);
        Assert.Contains("PhysicalDisk.DriveLetters", poisoned);
        Assert.Contains("Finding.Evidence", poisoned);
        Assert.Contains("DiagnosticSnapshot.Unavailable", poisoned);

        var json = Exporter.ToJson(snapshot, verdict);
        var html = WebUtility.HtmlDecode(Exporter.ToHtml(snapshot, verdict));
        foreach (var trace in Traces)
        {
            Assert.DoesNotContain(trace, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(trace, html, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("Neutre", json, StringComparison.Ordinal);
        Assert.Contains("Neutre", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Aucune_donnee_personnelle_ne_passe_par_le_verdict_calcule()
    {
        var snapshot = (DiagnosticSnapshot)Poisoned(typeof(DiagnosticSnapshot), [])!;
        snapshot = snapshot with
        {
            TakenAt = Now,
            Memory = Memory(15.8, 0.5),
            Processes = [snapshot.Processes[0] with { MemoryBytes = 9 * Go, CpuLoad = 0.9 }],
            StartupEntries = [.. Enumerable.Repeat(snapshot.StartupEntries![0] with { IsEnabled = true, ProtectedReason = null, TargetMissing = false }, 12)],
            Volumes = [snapshot.Volumes[0] with { TotalBytes = 400 * Go, FreeBytes = Go, IsSystem = false, Kind = VolumeKind.Fixed }],
            Disks = [snapshot.Disks[0] with { DriveLetters = [], Health = new() { State = HealthState.Unhealthy } }],
        };
        var verdict = new VerdictEngine().Evaluate(snapshot);
        Assert.True(verdict.Findings.Count >= 5);
        var output = Exporter.ToJson(snapshot, verdict) + WebUtility.HtmlDecode(Exporter.ToHtml(snapshot, verdict));
        Assert.All(Traces, t => Assert.DoesNotContain(t, output, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Go")]
    [InlineData("PC")]
    [InlineData("a")]
    [InlineData("disque")]
    public void Un_nom_de_compte_banal_n_abime_pas_nos_phrases(string user)
    {
        var snapshot = Healthy() with { Volumes = [SystemVolume(4, 476)] };
        var verdict = new VerdictEngine().Evaluate(snapshot);
        var html = new ReportExporter(new PersonalDataScrubber(user, "PC")).ToHtml(snapshot, verdict);
        Assert.DoesNotContain(PersonalDataScrubber.UserMark, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("Le disque C: est presque plein", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Le_json_est_versionne_avec_enums_en_texte_et_valeurs_inconnues_conservees()
    {
        var snapshot = Healthy() with { Cpu = new() };
        using var document = JsonDocument.Parse(Exporter.ToJson(snapshot, new VerdictEngine().Evaluate(snapshot)));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("good", root.GetProperty("verdict").GetProperty("state").GetString());
        Assert.Equal("ssd", root.GetProperty("disks")[0].GetProperty("media").GetString());
        Assert.Equal("C:", root.GetProperty("volumes")[0].GetProperty("drive").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("processor").GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("processor").GetProperty("temperatureCelsius").ValueKind);
        Assert.Equal("31.0.15.5222", root.GetProperty("graphicsCards")[0].GetProperty("driverVersion").GetString());
        Assert.Equal(TimeSpan.Zero, root.GetProperty("takenAt").GetDateTimeOffset().Offset);
    }

    [Fact]
    public void Une_liste_de_demarrage_illisible_reste_inconnue()
    {
        var snapshot = Healthy() with { StartupEntries = null };
        var verdict = new VerdictEngine().Evaluate(snapshot);
        using var document = JsonDocument.Parse(Exporter.ToJson(snapshot, verdict));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("startup").ValueKind);
        Assert.Contains("n'a pas pu être lue", WebUtility.HtmlDecode(Exporter.ToHtml(snapshot, verdict)), StringComparison.Ordinal);
    }

    [Fact]
    public void Une_mesure_non_numerique_n_empeche_pas_l_export()
    {
        var snapshot = Healthy() with { Processes = [Process("a", cpu: double.NaN)], Cpu = new() { Load = double.PositiveInfinity } };
        var verdict = new VerdictEngine().Evaluate(snapshot);
        Assert.NotEmpty(Exporter.ToJson(snapshot, verdict));
        Assert.NotEmpty(Exporter.ToHtml(snapshot, verdict));
    }

    [Fact]
    public void Le_html_est_autonome_sans_script_ni_ressource_externe()
    {
        foreach (var snapshot in new[] { Healthy(), Empty() })
        {
            var html = Exporter.ToHtml(snapshot, new VerdictEngine().Evaluate(snapshot));
            HtmlAssert.IsSelfContained(html);
            HtmlAssert.IsWellFormed(html);
        }
    }

    [Fact]
    public void Tout_texte_est_echappe()
    {
        const string attack = "<script>alert(1)</script>\"' onload=x &amp;";
        var snapshot = Healthy() with
        {
            Processes = [Process(attack, 9, 0.9)],
            Memory = Memory(15.8, 0.5),
            Os = new() { Name = attack },
            Disks = [Ssd(0) with { Model = attack }],
            Unavailable = [attack],
        };
        var html = Exporter.ToHtml(snapshot, new VerdictEngine().Evaluate(snapshot));
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        HtmlAssert.IsWellFormed(html);
    }

    /// <summary>
    /// Crée un objet dont CHAQUE propriété texte est empoisonnée. Un champ ajouté plus tard au diagnostic est donc
    /// couvert sans toucher à ce test.
    /// </summary>
    private static object? Poisoned(Type type, HashSet<string> visited, string owner = "")
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            visited.Add(owner);
            return NeverExported.Contains(owner) ? $"{Forbidden} {Poison}" : Poison;
        }

        if (type == typeof(DateTimeOffset))
        {
            return Now;
        }

        if (type == typeof(TimeSpan))
        {
            return TimeSpan.FromDays(1);
        }

        if (type.IsPrimitive)
        {
            return type == typeof(bool) ? true : Convert.ChangeType(1, type, null);
        }

        if (type.IsEnum)
        {
            return Enum.GetValues(type).GetValue(0);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            var item = type.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item))!;
            list.Add(Poisoned(item, visited, owner));
            return list;
        }

        var instance = Activator.CreateInstance(type)!;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            property.SetValue(instance, Poisoned(property.PropertyType, visited, $"{type.Name}.{property.Name}"));
        }

        return instance;
    }
}

internal static partial class HtmlAssert
{
    public static void IsSelfContained(string html)
    {
        foreach (var forbidden in new[] { "<script", "http://", "https://", "//", "src=", "href=", "url(", "@import", "<link", "<img", "<iframe", "javascript:" })
        {
            Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("lang=\"fr\"", html, StringComparison.Ordinal);
        Assert.Contains("prefers-color-scheme:dark", html, StringComparison.Ordinal);
        Assert.Contains("@media print", html, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
    }

    /// <summary>Balises toutes refermées dans l'ordre, identifiants uniques.</summary>
    public static void IsWellFormed(string html)
    {
        var body = html[html.IndexOf("<body", StringComparison.Ordinal)..];
        var stack = new Stack<string>();
        foreach (Match tag in TagPattern().Matches(body))
        {
            var name = tag.Groups[2].Value;
            if (tag.Groups[1].Length == 0)
            {
                stack.Push(name);
            }
            else if (name is not "html")
            {
                Assert.Equal(stack.Pop(), name);
            }
        }

        Assert.Empty(stack);
        var ids = IdPattern().Matches(body).Select(m => m.Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [GeneratedRegex("<(/?)([a-z0-9]+)[^>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(" id=\"[^\"]*\"")]
    private static partial Regex IdPattern();
}
