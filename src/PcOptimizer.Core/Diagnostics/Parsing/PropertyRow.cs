using System.Globalization;

namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Une ligne de résultat WMI, recopiée hors de WMI pour être interprétée et testée partout.</summary>
public sealed class PropertyRow(IReadOnlyDictionary<string, object?> values)
{
    public object? this[string name] => values.GetValueOrDefault(name);

    public string? Text(string name) =>
        this[name] is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    public long? Number(string name) => this[name] switch
    {
        byte v => v,
        sbyte v => v,
        short v => v,
        ushort v => v,
        int v => v,
        uint v => v,
        long v => v,
        ulong v => v <= long.MaxValue ? (long)v : null,
        // DeviceId et quelques compteurs sont des nombres écrits en texte.
        string v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        _ => null,
    };

    public bool? Flag(string name) => this[name] as bool?;

    public byte[]? Bytes(string name) => this[name] as byte[];

    public IReadOnlyList<int> Numbers(string name) => this[name] is ushort[] items ? [.. items.Select(i => (int)i)] : [];
}
