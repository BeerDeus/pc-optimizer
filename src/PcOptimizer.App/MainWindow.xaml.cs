using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using PcOptimizer.App.Controls;
using PcOptimizer.App.ViewModels;

namespace PcOptimizer.App;

public partial class MainWindow : Window
{
    /// <summary>En dessous, la navigation se réduit aux icônes.</summary>
    private const double CompactWidth = 1000;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    private ShellViewModel? _shell;
    private bool _closesAnyway;

    public MainWindow()
    {
        InitializeComponent();

        // Petit écran ou forte mise à l'échelle : la fenêtre ne doit jamais dépasser l'espace disponible.
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        Root.SizeChanged += (_, e) => IsCompact = e.NewSize.Width < CompactWidth;
        DataContextChanged += (_, e) => Attach(e.NewValue as ShellViewModel);
        Closing += OnClosing;
        Recap.CloseAnyway += (_, _) =>
        {
            _closesAnyway = true;
            Close();
        };
        Loaded += (_, _) => FocusNavigation();
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    /// <summary>Appelé quand l'application est lancée une seconde fois.</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();
    }

    private void Attach(ShellViewModel? shell)
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell.Operation.PropertyChanged -= OnOperationChanged;
        }

        _shell = shell;
        if (shell is not null)
        {
            shell.PropertyChanged += OnShellChanged;
            shell.Operation.PropertyChanged += OnOperationChanged;
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.CurrentScreen))
        {
            if (Navigation.IsKeyboardFocusWithin)
            {
                // Ctrl+N : le focus suit la sélection au lieu de rester sur l'écran quitté.
                Dispatcher.BeginInvoke(FocusNavigation);
            }

            ScreenArea.BeginAnimation(OpacityProperty, Motion.IsReduced
                ? null
                : new DoubleAnimation(0, 1, Motion.ScreenChange) { FillBehavior = FillBehavior.Stop });
        }
        else if (e.PropertyName == nameof(ShellViewModel.Dialog) && _shell is { HasDialog: false })
        {
            // Le récapitulatif avait pris le focus : le rendre à l'écran.
            Dispatcher.BeginInvoke(() => PrimaryButton.IsVisible ? PrimaryButton.Focus() : FocusNavigation());
        }
    }

    /// <summary>Le bouton principal disparaît pendant l'opération, puis revient : le focus clavier suit au lieu de se perdre.</summary>
    private void OnOperationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(OperationHost.IsRunning) || _shell is null || _shell.HasDialog)
        {
            return;
        }

        var focusWasOnAction = PrimaryButton.IsKeyboardFocused || Progress.IsKeyboardFocusWithin;
        if (focusWasOnAction)
        {
            Dispatcher.BeginInvoke(() => _shell.Operation.IsRunning ? Progress.FocusCancel() : PrimaryButton.Focus());
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_shell is null)
        {
            return;
        }

        if (_shell.IsModifying)
        {
            if (_closesAnyway)
            {
                // Surtout pas d'annulation : elle retirerait la copie déjà faite. Le journal permet de reprendre.
                return;
            }

            // Le récapitulatif dit alors ce qui se passe, et propose « Annuler » ou, si l'action se reprend, de fermer quand même.
            e.Cancel = true;
            Recap.ExplainWhyWindowStaysOpen();
            return;
        }

        _shell.Operation.RequestCancel();
    }

    private bool FocusNavigation() =>
        Navigation.ItemContainerGenerator.ContainerFromItem(Navigation.SelectedItem) is ListBoxItem item && item.Focus();
}
