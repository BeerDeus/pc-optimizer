using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PcOptimizer.App.ViewModels;

/// <summary>Bouton principal de l'en-tête. Son libellé dit ce qui va se passer.</summary>
public sealed record PrimaryAction(string Label, ICommand Command, string? Icon = null);

/// <summary>
/// Base des écrans. L'en-tête (titre, phrase, bouton principal) est dessiné par la fenêtre à partir de ces propriétés :
/// un écran ne peut donc pas avoir deux boutons principaux.
/// </summary>
public abstract partial class ScreenViewModel : ObservableObject
{
    public abstract string Title { get; }

    public abstract string Description { get; }

    /// <summary><c>null</c> = aucun bouton principal dans cet état.</summary>
    [ObservableProperty]
    public partial PrimaryAction? PrimaryAction { get; protected set; }

    [ObservableProperty]
    public partial NoticeViewModel? Notice { get; protected set; }

    /// <summary>Appelé à chaque affichage de l'écran.</summary>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    protected void ShowNotice(NoticeKind kind, string text, string? actionLabel = null, Action? action = null) =>
        Notice = new NoticeViewModel(kind, text, actionLabel, action, () => Notice = null);
}
