using CommunityToolkit.Mvvm.Input;

namespace PcOptimizer.App.ViewModels;

public enum NoticeKind
{
    Information,
    Success,
    Warning,
    Blocking,
}

/// <summary>Bandeau de message. Une couleur est toujours accompagnée d'une icône et d'un texte.</summary>
public sealed class NoticeViewModel
{
    public NoticeViewModel(NoticeKind kind, string text, string? actionLabel = null, Action? action = null, Action? dismiss = null)
    {
        Kind = kind;
        Text = text;
        ActionLabel = action is null ? null : actionLabel;
        ActionCommand = action is null ? null : new RelayCommand(action);
        DismissCommand = dismiss is null ? null : new RelayCommand(dismiss);
    }

    public NoticeKind Kind { get; }

    public string Text { get; }

    /// <summary>Marche à suivre, numérotée sous le texte.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    public string? ActionLabel { get; }

    public IRelayCommand? ActionCommand { get; }

    /// <summary><c>null</c> = le bandeau reste tant que sa cause existe.</summary>
    public IRelayCommand? DismissCommand { get; }
}
