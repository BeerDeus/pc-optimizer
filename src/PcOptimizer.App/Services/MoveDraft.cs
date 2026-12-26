namespace PcOptimizer.App.Services;

public sealed record MoveProposal(string SourcePath, bool IsFolder);

/// <summary>Élément choisi dans un autre écran, que l'écran Déplacement reprend à son affichage. Rien n'est lancé.</summary>
public sealed class MoveDraft
{
    private MoveProposal? _proposal;

    public void Propose(string sourcePath, bool isFolder) => _proposal = new MoveProposal(sourcePath, isFolder);

    /// <summary>Rend la proposition une seule fois.</summary>
    public MoveProposal? Take()
    {
        var proposal = _proposal;
        _proposal = null;
        return proposal;
    }
}
