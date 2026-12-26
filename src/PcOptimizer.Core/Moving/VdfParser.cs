using System.Text;

namespace PcOptimizer.Core.Moving;

/// <summary>Nœud du format texte de Valve : soit une valeur, soit des enfants.</summary>
internal sealed class VdfNode
{
    public string? Value { get; init; }

    public List<KeyValuePair<string, VdfNode>> Children { get; } = [];

    /// <summary>Premier enfant de ce nom, sans tenir compte des majuscules.</summary>
    public VdfNode? this[string key] =>
        Children.Find(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
}

/// <summary>Lecteur de libraryfolders.vdf et appmanifest_*.acf.</summary>
internal static class VdfParser
{
    private const int MaxDepth = 64;

    /// <returns><c>null</c> si le texte est abîmé : mieux vaut « inconnu » qu'une lecture partielle.</returns>
    public static VdfNode? Parse(string text)
    {
        var position = 0;
        var root = new VdfNode();
        return ReadChildren(text, ref position, root, depth: 0) ? root : null;
    }

    private static bool ReadChildren(string text, ref int position, VdfNode parent, int depth)
    {
        if (depth > MaxDepth)
        {
            return false;
        }

        while (true)
        {
            var token = Next(text, ref position);
            switch (token.Kind)
            {
                case TokenKind.End:
                    return depth == 0;
                case TokenKind.Close:
                    return depth > 0;
                case TokenKind.Text:
                    break;
                default:
                    return false;
            }

            var value = Next(text, ref position);
            if (value.Kind == TokenKind.Text)
            {
                parent.Children.Add(new(token.Text, new VdfNode { Value = value.Text }));
                continue;
            }

            var child = new VdfNode();
            if (value.Kind != TokenKind.Open || !ReadChildren(text, ref position, child, depth + 1))
            {
                return false;
            }

            parent.Children.Add(new(token.Text, child));
        }
    }

    private enum TokenKind
    {
        End,
        Open,
        Close,
        Text,
        Invalid,
    }

    private static (TokenKind Kind, string Text) Next(string text, ref int position)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]) || text[position] == '\uFEFF')
            {
                position++;
            }
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
            {
                var end = text.IndexOf('\n', position);
                position = end < 0 ? text.Length : end;
            }
            else
            {
                break;
            }
        }

        if (position >= text.Length)
        {
            return (TokenKind.End, string.Empty);
        }

        return text[position] switch
        {
            '{' => (TokenKind.Open, Advance(ref position)),
            '}' => (TokenKind.Close, Advance(ref position)),
            '"' => Quoted(text, ref position),
            _ => Bare(text, ref position),
        };
    }

    private static string Advance(ref int position)
    {
        position++;
        return string.Empty;
    }

    private static (TokenKind Kind, string Text) Quoted(string text, ref int position)
    {
        var builder = new StringBuilder();
        for (position++; position < text.Length; position++)
        {
            var c = text[position];
            if (c == '"')
            {
                position++;
                return (TokenKind.Text, builder.ToString());
            }

            if (c == '\\' && position + 1 < text.Length)
            {
                c = text[++position] switch { 'n' => '\n', 't' => '\t', var other => other };
            }

            builder.Append(c);
        }

        return (TokenKind.Invalid, string.Empty);
    }

    private static (TokenKind Kind, string Text) Bare(string text, ref int position)
    {
        var start = position;
        while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
        {
            position++;
        }

        return (TokenKind.Text, text[start..position]);
    }
}
