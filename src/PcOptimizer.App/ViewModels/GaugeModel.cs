using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;

namespace PcOptimizer.App.ViewModels;

public enum GaugeTone
{
    /// <summary>Espace occupé : la couleur suit la place restante.</summary>
    Used,

    /// <summary>Part concernée par l'action proposée (récupérable, à déplacer) : hachurée, donc reconnaissable sans la couleur.</summary>
    Marked,
    Tree1,
    Tree2,
    Tree3,
    Tree4,
    Tree5,
    Tree6,
}

public enum GaugeLevel
{
    Comfortable,

    /// <summary>Moins de 15 % libres.</summary>
    Low,

    /// <summary>Moins de 5 % libres.</summary>
    Critical,
}

public sealed record GaugeSegment(string Label, long Bytes, GaugeTone Tone = GaugeTone.Used)
{
    public string LegendText => $"{Label} : {Format.Size(Bytes)}";
}

/// <summary>Échantillon plein de la couleur d'un segment, avec son texte.</summary>
public sealed record GaugeLegendItem(string Text, IReadOnlyList<GaugeSegment> Segments, long Total, GaugeLevel Level);

/// <summary>Contenu d'une jauge de disque : calculs et textes, sans dessin.</summary>
public sealed record GaugeModel
{
    public required string Title { get; init; }

    public string? Subtitle { get; init; }

    public long? TotalBytes { get; init; }

    public long? FreeBytes { get; init; }

    public IReadOnlyList<GaugeSegment> Segments { get; init; } = [];

    /// <summary>État prévu après l'action. <c>null</c> = pas de comparaison.</summary>
    public long? FreeAfterBytes { get; init; }

    public IReadOnlyList<GaugeSegment> SegmentsAfter { get; init; } = [];

    /// <summary>Le disque qui porte cet espace annonce une panne : l'espace libre n'est alors plus une bonne nouvelle.</summary>
    public bool IsFailing { get; init; }

    public bool IsKnown => TotalBytes is > 0 && FreeBytes is not null;

    public bool HasAfter => IsKnown && FreeAfterBytes is not null;

    /// <summary>Une légende n'apprend rien quand il n'y a qu'un segment « occupé ».</summary>
    public bool HasLegend => IsKnown && Legend.Count > 1;

    public IReadOnlyList<GaugeLegendItem> Legend =>
    [
        .. Segments.Concat(SegmentsAfter)
            .Where(s => s.Bytes > 0)
            .DistinctBy(s => (s.Label, s.Tone))
            .Select(s => new GaugeLegendItem(s.LegendText, [s], s.Bytes, Level)),
    ];

    public GaugeLevel Level => LevelOf(TotalBytes, FreeBytes);

    public GaugeLevel LevelAfter => LevelOf(TotalBytes, FreeAfterBytes);

    public string FreeText => IsKnown ? Free(FreeBytes!.Value) : "Taille inconnue";

    public string? TotalText => IsKnown ? $"sur {Format.Size(TotalBytes)}" : null;

    public string? FreeAfterText => HasAfter ? Free(FreeAfterBytes!.Value) : null;

    public string? LevelText => IsFailing ? "Panne annoncée" : (IsKnown ? Level : GaugeLevel.Comfortable) switch
    {
        GaugeLevel.Low => "Peu de place",
        GaugeLevel.Critical => "Presque plein",
        _ => null,
    };

    /// <summary>Lu tel quel par un lecteur d'écran.</summary>
    public string AccessibleText
    {
        get
        {
            var parts = new List<string> { Title };
            if (Subtitle is not null)
            {
                parts.Add(Subtitle);
            }

            parts.Add(IsKnown ? $"{FreeText} {TotalText}" : FreeText);
            if (LevelText is { } level)
            {
                parts.Add(level);
            }

            if (HasLegend)
            {
                parts.AddRange(Legend.Select(i => i.Text));
            }

            if (HasAfter)
            {
                parts.Add($"après l'action : {FreeAfterText}");
            }

            return string.Join(", ", parts);
        }
    }

    public static GaugeModel FromVolume(VolumeInfo volume, bool isFailing = false)
    {
        ArgumentNullException.ThrowIfNull(volume);
        var used = volume is { TotalBytes: > 0, FreeBytes: { } free } ? Math.Max(0, volume.TotalBytes.Value - free) : (long?)null;
        return new GaugeModel
        {
            Title = $"Disque {DriveName(volume)}",
            Subtitle = Describe(volume),
            IsFailing = isFailing,
            TotalBytes = volume.TotalBytes,
            FreeBytes = volume.FreeBytes,
            Segments = used is { } bytes ? [new GaugeSegment("Occupé", bytes)] : [],
        };
    }

    /// <summary>« C: » plutôt que « C:\ ».</summary>
    public static string DriveName(VolumeInfo volume) => volume.Root.TrimEnd('\\');

    private static string? Describe(VolumeInfo volume)
    {
        var label = string.IsNullOrWhiteSpace(volume.Label) ? null : volume.Label.Trim();
        return (volume.IsSystem, label, volume.Kind) switch
        {
            (true, null, _) => "Windows",
            (true, _, _) when label.Contains("Windows", StringComparison.OrdinalIgnoreCase) => label,
            (true, _, _) => $"{label}, contient Windows",
            (false, not null, _) => label,
            (false, null, VolumeKind.Removable) => "Amovible",
            _ => null,
        };
    }

    private static GaugeLevel LevelOf(long? total, long? free) => total is > 0 && free is { } value
        ? ((double)value / total.Value) switch
        {
            < 0.05 => GaugeLevel.Critical,
            < 0.15 => GaugeLevel.Low,
            _ => GaugeLevel.Comfortable,
        }
        : GaugeLevel.Comfortable;

    private static string Free(long bytes)
    {
        var size = Format.Size(bytes);
        // « 1,5 Go libre » mais « 2 Go libres ».
        var singular = size[0] is '0' or '1' && (size.Length < 2 || !char.IsAsciiDigit(size[1]));
        return $"{size} {(singular ? "libre" : "libres")}";
    }
}
