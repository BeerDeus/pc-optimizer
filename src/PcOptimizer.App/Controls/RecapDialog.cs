using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.App.Controls;

/// <summary>
/// Récapitulatif avant action, puis avancement, puis résultat vérifié, dans un même panneau modal.
/// Le focus part toujours sur « Annuler », reste dans le panneau, et Échap renonce.
/// </summary>
[TemplatePart(Name = CancelPart, Type = typeof(Button))]
[TemplatePart(Name = ClosePart, Type = typeof(Button))]
[TemplatePart(Name = ProgressPart, Type = typeof(ProgressPanel))]
[TemplatePart(Name = BodyPart, Type = typeof(ScrollViewer))]
[TemplatePart(Name = CloseAnywayPart, Type = typeof(Button))]
public sealed class RecapDialog : Control
{
    private const string CancelPart = "PART_Cancel";
    private const string ClosePart = "PART_Close";
    private const string ProgressPart = "PART_Progress";
    private const string BodyPart = "PART_Body";
    private const string CloseAnywayPart = "PART_CloseAnyway";

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(RecapViewModel), typeof(RecapDialog), new PropertyMetadata(null, OnModelChanged));

    private static readonly DependencyPropertyKey ClosingHintKey = DependencyProperty.RegisterReadOnly(
        nameof(ClosingHint), typeof(string), typeof(RecapDialog), new PropertyMetadata(null));

    public static readonly DependencyProperty ClosingHintProperty = ClosingHintKey.DependencyProperty;

    static RecapDialog()
    {
        IsTabStopProperty.OverrideMetadata(typeof(RecapDialog), new FrameworkPropertyMetadata(false));

        // Tab et les flèches tournent dans le panneau sans jamais en sortir.
        KeyboardNavigation.TabNavigationProperty.OverrideMetadata(
            typeof(RecapDialog), new FrameworkPropertyMetadata(KeyboardNavigationMode.Cycle));
        KeyboardNavigation.ControlTabNavigationProperty.OverrideMetadata(
            typeof(RecapDialog), new FrameworkPropertyMetadata(KeyboardNavigationMode.Cycle));
        KeyboardNavigation.DirectionalNavigationProperty.OverrideMetadata(
            typeof(RecapDialog), new FrameworkPropertyMetadata(KeyboardNavigationMode.Contained));
    }

    private static readonly DependencyPropertyKey HasMoreBelowKey = DependencyProperty.RegisterReadOnly(
        nameof(HasMoreBelow), typeof(bool), typeof(RecapDialog), new PropertyMetadata(false));

    public static readonly DependencyProperty HasMoreBelowProperty = HasMoreBelowKey.DependencyProperty;

    /// <summary>Une partie du récapitulatif reste à lire plus bas : le pied le signale.</summary>
    public bool HasMoreBelow => (bool)GetValue(HasMoreBelowProperty);

    /// <summary><c>null</c> = panneau fermé.</summary>
    public RecapViewModel? Model
    {
        get => (RecapViewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>Affiché si l'utilisateur essaie de fermer la fenêtre pendant l'action.</summary>
    public string? ClosingHint => (string?)GetValue(ClosingHintProperty);

    /// <summary>L'utilisateur ferme malgré l'action en cours. L'action n'est pas annulée : elle reprendra à la prochaine ouverture.</summary>
    public event EventHandler? CloseAnyway;

    public void ExplainWhyWindowStaysOpen() => SetValue(
        ClosingHintKey,
        "Une action est en cours. " + (Model?.InterruptionText ?? "Annulez-la ou attendez la fin avant de fermer l'application."));

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild(BodyPart) is ScrollViewer body)
        {
            body.ScrollChanged += (_, _) => SetValue(HasMoreBelowKey, body.ScrollableHeight - body.VerticalOffset > 8);
        }

        if (GetTemplateChild(CloseAnywayPart) is Button button)
        {
            button.Click += (_, _) => CloseAnyway?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RecapDialogPeer(this);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Escape && Model is { } model)
        {
            // Pendant l'action, Échap ne fait rien : l'annulation passe par son bouton, sans geste accidentel.
            if (model.CloseCommand.CanExecute(null))
            {
                model.CloseCommand.Execute(null);
            }

            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private static void OnModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var dialog = (RecapDialog)d;
        if (e.OldValue is RecapViewModel old)
        {
            old.PropertyChanged -= dialog.OnStageChanged;
        }

        if (e.NewValue is RecapViewModel model)
        {
            dialog.SetValue(ClosingHintKey, null);
            model.PropertyChanged += dialog.OnStageChanged;
            dialog.FocusDefault();
        }
    }

    private void OnStageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecapViewModel.Stage))
        {
            FocusDefault();
        }
    }

    /// <summary>Après la mise en page, car le bouton visé vient d'apparaître.</summary>
    private void FocusDefault() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if (Model is not { } model)
        {
            return;
        }

        ApplyTemplate();
        switch (model.Stage)
        {
            case RecapStage.Review:
                (GetTemplateChild(CancelPart) as Button)?.Focus();
                break;
            case RecapStage.Running:
                (GetTemplateChild(ProgressPart) as ProgressPanel)?.FocusCancel();
                break;
            default:
                (GetTemplateChild(ClosePart) as Button)?.Focus();
                break;
        }
    });

    private sealed class RecapDialogPeer(RecapDialog owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Window;

        protected override string GetClassNameCore() => nameof(RecapDialog);

        protected override string GetNameCore() => ((RecapDialog)Owner).Model?.Recap.Title ?? string.Empty;

        protected override string GetHelpTextCore() => ((RecapDialog)Owner).Model?.Recap.Description ?? string.Empty;

        protected override bool IsDialogCore() => true;
    }
}
