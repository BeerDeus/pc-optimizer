using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace PcOptimizer.Core.Common;

/// <summary>Cellule de tableau. <paramref name="IsNumber"/> aligne à droite.</summary>
internal readonly record struct HtmlCell(string Text, bool IsNumber = false)
{
    public static implicit operator HtmlCell(string text) => new(text);
}

/// <summary>
/// Construit une page HTML autonome. Aucune méthode n'accepte de HTML brut : tout texte est échappé ici et nulle part ailleurs.
/// </summary>
internal sealed class HtmlReportBuilder
{
    // Accents lisibles dans la source ; < > & " ' restent toujours échappés.
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>Palette de docs/DESIGN.md. À l'impression, toujours la version claire.</summary>
    private const string Css = """
        :root{color-scheme:light dark;--bg:#F4F6F5;--surface:#FFFFFF;--raised:#EBEFED;--border:#DCE3E0;--text:#16211E;--text2:#52605B;--accent:#0C6B5E;--good:#1F6F43;--good-soft:#E1F2E7;--info:#2B5F8C;--info-soft:#E3EEF7;--warn:#8A5200;--warn-soft:#FBEFD9;--bad:#A8322B;--bad-soft:#FAE6E3}
        @media screen and (prefers-color-scheme:dark){:root{--bg:#121917;--surface:#1B2422;--raised:#26312E;--border:#2F3C38;--text:#EAF1EE;--text2:#A6B5AF;--accent:#5FCBB6;--good:#7FD3A0;--good-soft:#1B3626;--info:#8DBDE6;--info-soft:#1C3042;--warn:#F0BC6B;--warn-soft:#3B2D15;--bad:#F39A90;--bad-soft:#42221F}}
        *{box-sizing:border-box}
        body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif}
        .page{max-width:1080px;margin:0 auto;padding:32px}
        h1{font-size:24px;line-height:1.3;margin:0 0 4px}
        h2{font-size:17px;line-height:1.4;margin:0 0 12px}
        h3{font-size:14px;margin:0}
        p{margin:0 0 8px;max-width:680px}
        .muted{color:var(--text2)}
        section{background:var(--surface);border:1px solid var(--border);border-radius:10px;padding:20px;margin-top:16px}
        .display{font-size:34px;line-height:1.2;font-weight:600;margin:0 0 8px}
        .notice{border-radius:6px;padding:12px 16px;margin:12px 0 16px;max-width:none}
        .badge{display:inline-block;border-radius:4px;padding:2px 8px;font-size:12.5px;font-weight:600}
        .good{color:var(--good);background:var(--good-soft)}
        .info{color:var(--info);background:var(--info-soft)}
        .warn{color:var(--warn);background:var(--warn-soft)}
        .bad{color:var(--bad);background:var(--bad-soft)}
        .finding{border-top:1px solid var(--border);padding:16px 0 8px}
        .finding h3{margin:8px 0 4px;font-size:15px}
        ul{margin:4px 0 8px;padding-left:20px}
        .scroll{overflow-x:auto;margin-bottom:16px}
        table{border-collapse:collapse;width:100%}
        caption{text-align:left;color:var(--text2);padding-bottom:8px}
        th,td{text-align:left;vertical-align:top;padding:8px 12px 8px 0;border-bottom:1px solid var(--border);overflow-wrap:anywhere}
        thead th{color:var(--text2);font-weight:600}
        tbody th{font-weight:600}
        .num{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
        .gauge{height:14px;border-radius:5px;background:var(--raised);overflow:hidden;margin:4px 0 12px;print-color-adjust:exact;-webkit-print-color-adjust:exact}
        .gauge span{display:block;height:100%;background:var(--accent)}
        .gauge .low{background:var(--warn)}
        .gauge .critical{background:var(--bad)}
        footer{margin-top:24px}
        @media print{body{background:#FFFFFF}.page{padding:0;max-width:none}section,.finding,tr{break-inside:avoid}h2{break-after:avoid}}
        """;

    private readonly StringBuilder _body = new();
    private int _sections;

    public HtmlReportBuilder Header(string title, string subtitle)
    {
        _body.Append("<header>");
        Element("h1", title);
        Paragraph(subtitle, muted: true);
        _body.Append("</header>\n<main>\n");
        return this;
    }

    public HtmlReportBuilder Section(string title, Action content)
    {
        var id = "s" + (++_sections).ToString(CultureInfo.InvariantCulture);
        _body.Append("<section aria-labelledby=\"").Append(id).Append("\"><h2 id=\"").Append(id).Append("\">");
        Text(title);
        _body.Append("</h2>\n");
        content();
        _body.Append("</section>\n");
        return this;
    }

    public void Display(string text) => Element("p", text, "display");

    public void Paragraph(string text, bool muted = false) => Element("p", text, muted ? "muted" : null);

    /// <param name="tone">good, info, warn ou bad.</param>
    public void Notice(string text, string tone) => Element("p", text, "notice " + tone);

    public void List(IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        _body.Append("<ul>");
        foreach (var item in items)
        {
            Element("li", item);
        }

        _body.Append("</ul>\n");
    }

    public void Finding(string badge, string tone, string kind, string title, string explanation, string? recommendation, IReadOnlyList<string> evidence)
    {
        _body.Append("<article class=\"finding\">");
        Element("span", badge, "badge " + tone);
        _body.Append(' ');
        Element("span", kind, "muted");
        Element("h3", title);
        Paragraph(explanation);
        if (recommendation is not null)
        {
            _body.Append("<p><strong>À faire : </strong>");
            Text(recommendation);
            _body.Append("</p>\n");
        }

        if (evidence.Count > 0)
        {
            Paragraph("Mesures :", muted: true);
            List(evidence);
        }

        _body.Append("</article>\n");
    }

    public void Gauge(string label, double usedRatio)
    {
        var used = Math.Clamp(usedRatio, 0, 1);
        var tone = used > 0.95 ? "critical" : used > 0.85 ? "low" : "used";
        _body.Append("<div class=\"gauge\" role=\"img\" aria-label=\"");
        Text(label);
        _body.Append("\"><span class=\"").Append(tone).Append("\" style=\"width:")
            .Append((used * 100).ToString("0.#", CultureInfo.InvariantCulture)).Append("%\"></span></div>\n");
    }

    /// <summary>Tableau dont la première colonne sert d'en-tête de ligne.</summary>
    public void Table(string caption, IReadOnlyList<HtmlCell> headers, IEnumerable<IReadOnlyList<HtmlCell>> rows)
    {
        // Focalisable : un tableau large défile aussi au clavier.
        _body.Append("<div class=\"scroll\" tabindex=\"0\" role=\"region\" aria-label=\"");
        Text(caption);
        _body.Append("\"><table><caption>");
        Text(caption);
        _body.Append("</caption><thead><tr>");
        foreach (var header in headers)
        {
            Cell("th", header, "col");
        }

        _body.Append("</tr></thead><tbody>\n");
        foreach (var row in rows)
        {
            _body.Append("<tr>");
            for (var i = 0; i < row.Count; i++)
            {
                Cell(i == 0 ? "th" : "td", row[i], i == 0 ? "row" : null);
            }

            _body.Append("</tr>\n");
        }

        _body.Append("</tbody></table></div>\n");
    }

    /// <summary>Tableau « propriété : valeur ».</summary>
    public void Properties(string caption, params (string Label, string Value)[] values) =>
        Table(caption, ["Élément", "Valeur"], values.Select(v => new HtmlCell[] { v.Label, v.Value }));

    public string Build(string title, string footer)
    {
        var page = new StringBuilder(_body.Length + Css.Length + 1024);
        page.Append("<!DOCTYPE html>\n<html lang=\"fr\">\n<head>\n<meta charset=\"utf-8\">\n")

            // Interdit au navigateur toute requête, quel que soit le contenu.
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>")
            .Append(Encoder.Encode(title)).Append("</title>\n<style>\n").Append(Css).Append("\n</style>\n</head>\n<body>\n<div class=\"page\">\n")
            .Append(_body).Append("</main>\n<footer><p class=\"muted\">").Append(Encoder.Encode(footer))
            .Append("</p></footer>\n</div>\n</body>\n</html>\n");
        return page.ToString();
    }

    private void Element(string tag, string text, string? cssClass = null)
    {
        _body.Append('<').Append(tag);
        if (cssClass is not null)
        {
            _body.Append(" class=\"").Append(cssClass).Append('"');
        }

        _body.Append('>');
        Text(text);
        _body.Append("</").Append(tag).Append(">\n");
    }

    private void Cell(string tag, HtmlCell cell, string? scope)
    {
        _body.Append('<').Append(tag);
        if (scope is not null)
        {
            _body.Append(" scope=\"").Append(scope).Append('"');
        }

        if (cell.IsNumber)
        {
            _body.Append(" class=\"num\"");
        }

        _body.Append('>');
        Text(cell.Text);
        _body.Append("</").Append(tag).Append('>');
    }

    private void Text(string text) => _body.Append(Encoder.Encode(text));
}
