namespace PcOptimizer.App.Services;

/// <summary>Élément choisi dans un autre écran, que l'écran Déplacement reprend à son affichage. Rien n'est lancé.</summary>
public sealed class MoveDraft
{
    private string? _source;

    public void Propose(string sourcePath) => _source = sourcePath;

    /// <summary>Rend la proposition une seule fois.</summary>
    public string? Take()
    {
        var source = _source;
        _source = null;
        return source;
    }
}
