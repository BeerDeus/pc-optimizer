using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcOptimizer.App;
using PcOptimizer.App.Composition;
using PcOptimizer.App.Controls;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Settings;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

/// <summary>Comportement de la vraie fenêtre : clavier, accessibilité, thèmes.</summary>
public class WindowTests
{
    [Fact]
    public Task Le_recapitulatif_prend_le_focus_sur_annuler_et_le_garde() => WithWindowAsync(async (window, shell) =>
    {
        _ = shell.ShowRecapAsync(Recaps.Irreversible);
        await WpfHost.IdleAsync();
        var dialog = Find<RecapDialog>(window);
        Assert.Equal("Annuler", Assert.IsType<Button>(FocusManager.GetFocusedElement(window)).Content);

        // Tab, puis Maj+Tab, sur plusieurs tours complets : jamais un élément derrière le panneau.
        foreach (var direction in new[] { FocusNavigationDirection.Next, FocusNavigationDirection.Previous })
        {
            for (var i = 0; i < 12; i++)
            {
                ((UIElement)FocusManager.GetFocusedElement(window)).MoveFocus(new TraversalRequest(direction));
                Assert.True(dialog.IsAncestorOf((DependencyObject)FocusManager.GetFocusedElement(window)), "Le focus est sorti du récapitulatif.");
            }
        }
    });

    [Fact]
    public Task Echap_renonce_mais_n_interrompt_pas_une_action() => WithWindowAsync(async (window, shell) =>
    {
        var refused = shell.ShowRecapAsync(Recaps.Reversible);
        await WpfHost.IdleAsync();
        PressEscape(window);
        Assert.Null(await refused.WaitAsync(TimeSpan.FromSeconds(10)));
        await WpfHost.IdleAsync();
        Assert.Equal(Visibility.Collapsed, Find<RecapDialog>(window).Visibility);

        var release = new TaskCompletionSource();
        var running = shell.ShowRecapAsync(Recaps.Running(release));
        await WpfHost.IdleAsync();
        shell.Dialog!.ConfirmCommand.Execute(null);
        await WpfHost.IdleAsync();
        PressEscape(window);
        Assert.True(shell.IsModifying);

        // Fermer la fenêtre pendant une modification est refusé, avec une explication.
        window.Close();
        Assert.True(window.IsLoaded);
        Assert.NotNull(Find<RecapDialog>(window).ClosingHint);

        release.SetResult();
        await Wait.UntilAsync(() => shell.Dialog.Stage == RecapStage.Finished);
        shell.Dialog.CloseCommand.Execute(null);
        Assert.NotNull(await running.WaitAsync(TimeSpan.FromSeconds(10)));
    });

    [Fact]
    public Task Fermer_pendant_un_deplacement_ne_l_annule_pas() => WithWindowAsync(async (window, shell) =>
    {
        var release = new TaskCompletionSource();
        var cancelled = false;
        var request = Recaps.Create(
            new PcOptimizer.Core.Actions.ActionRecap { Title = "Déplacer", Description = "…" },
            "Copier",
            async (_, token) =>
            {
                token.Register(() => cancelled = true);
                await release.Task;
                throw new InvalidOperationException("fin du test");
            }) with
        {
            InterruptionText = "Vous pourrez reprendre.",
        };
        _ = shell.ShowRecapAsync(request);
        await WpfHost.IdleAsync();
        shell.Dialog!.ConfirmCommand.Execute(null);
        await WpfHost.IdleAsync();

        window.Close();
        Assert.True(window.IsLoaded);
        await WpfHost.IdleAsync();
        var button = Descendants<Button>(window).Single(b => b.IsVisible && b.Content as string == "Fermer quand même");
        var closed = false;
        window.Closed += (_, _) => closed = true;
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
        await WpfHost.IdleAsync();
        Assert.True(closed);
        Assert.False(cancelled);
        release.SetResult();
    });

    [Fact]
    public Task Le_recapitulatif_masque_le_reste_aux_lecteurs_d_ecran() => WithWindowAsync(async (window, shell) =>
    {
        var area = Find<BackgroundArea>(window);
        var peer = UIElementAutomationPeer.CreatePeerForElement(area);
        Assert.NotEmpty(peer.GetChildren());
        _ = shell.ShowRecapAsync(Recaps.Reversible);
        await WpfHost.IdleAsync();
        peer.ResetChildrenCache();
        Assert.Empty(peer.GetChildren() ?? []);
        Assert.False(area.IsHitTestVisible);

        var dialog = UIElementAutomationPeer.CreatePeerForElement(Find<RecapDialog>(window));
        Assert.Equal(AutomationControlType.Window, dialog.GetAutomationControlType());
        Assert.Equal("Désactiver Spotify au démarrage", dialog.GetName());
        Assert.True(dialog.IsDialog());
    });

    [Fact]
    public Task La_jauge_est_lue_comme_une_seule_valeur() => WithWindowAsync(async (window, _) =>
    {
        await WpfHost.IdleAsync();
        var peer = UIElementAutomationPeer.CreatePeerForElement(Find<DiskGauge>(window));
        Assert.StartsWith("Disque C:", peer.GetName(), StringComparison.Ordinal);
        Assert.Empty(peer.GetChildren() ?? []);
        var range = Assert.IsAssignableFrom<IRangeValueProvider>(peer.GetPattern(PatternInterface.RangeValue));
        Assert.True(range.IsReadOnly);
        Assert.InRange(range.Value, 40, 50); // 512 Go libres sur 930
    });

    [Fact]
    public Task Chaque_bouton_a_un_nom_accessible() => WithWindowAsync(async (window, shell) =>
    {
        foreach (var screen in FeatureSet.Delivered.Screens)
        {
            shell.Navigate(screen.Id);
            shell.ReportUnexpectedError();
            await WpfHost.IdleAsync();
            foreach (var control in Descendants<Control>(window).Where(c => c.IsVisible && c is Button or CheckBox or RadioButton or ComboBox or TextBox))
            {
                var name = UIElementAutomationPeer.CreatePeerForElement(control)?.GetName();
                Assert.False(string.IsNullOrWhiteSpace(name), $"{screen.Title} : {control.GetType().Name} sans nom accessible.");
            }
        }
    });

    [Fact]
    public Task Chaque_ligne_de_liste_se_lit_en_entier() => WithWindowAsync(async (window, shell) =>
    {
        foreach (var screen in FeatureSet.Delivered.Screens)
        {
            shell.Navigate(screen.Id);
            await WpfHost.IdleAsync();
            if (shell.CurrentScreen!.PrimaryAction is { Command: var command } && screen.Id is ScreenId.Diagnostic or ScreenId.DiskSpace)
            {
                command.Execute(null);
                await Wait.UntilAsync(() => !shell.Operation.IsRunning);
                await WpfHost.IdleAsync();
            }

            foreach (var tabs in Descendants<TabControl>(window).ToList().DefaultIfEmpty(null))
            {
                for (var i = 0; i < (tabs?.Items.Count ?? 1); i++)
                {
                    tabs?.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, i);
                    await WpfHost.IdleAsync();
                    foreach (var item in Descendants<ListBoxItem>(window).Where(x => x.IsVisible))
                    {
                        var name = System.Windows.Automation.AutomationProperties.GetName(item);
                        Assert.False(string.IsNullOrWhiteSpace(name) || name.Contains('{', StringComparison.Ordinal), $"{screen.Title} : ligne lue « {name} ».");
                    }
                }
            }
        }
    });

    [Fact]
    public Task Un_seul_bouton_principal_par_ecran() => WithWindowAsync(async (window, shell) =>
    {
        var style = Application.Current.FindResource("Button.Primary");
        foreach (var screen in FeatureSet.Delivered.Screens)
        {
            shell.Navigate(screen.Id);
            await WpfHost.IdleAsync();
            Assert.InRange(Descendants<Button>(window).Count(b => b.IsVisible && b.Style == style), 0, 1);
        }
    });

    [Fact]
    public Task La_navigation_se_reduit_sous_1000_px() => WithWindowAsync(async (window, _) =>
    {
        var root = (FrameworkElement)window.FindName("Root");
        root.Width = 1180;
        await WpfHost.IdleAsync();
        Assert.False(window.IsCompact);
        root.Width = 900;
        await WpfHost.IdleAsync();
        Assert.True(window.IsCompact);
    });

    [Fact]
    public Task Les_trois_themes_ont_les_memes_cles_et_un_contraste_suffisant() => WpfHost.RunAsync(() =>
    {
        var light = ThemeManager.Load(EffectiveTheme.Light);
        foreach (var other in new[] { EffectiveTheme.Dark, EffectiveTheme.HighContrast })
        {
            Assert.Equal(Keys(light), Keys(ThemeManager.Load(other)));
        }

        foreach (var theme in new[] { light, ThemeManager.Load(EffectiveTheme.Dark) })
        {
            foreach (var background in new[] { "Background", "Surface", "Raised" })
            {
                AssertContrast(theme, "Text", background, 4.5);
                AssertContrast(theme, "TextSecondary", background, 4.5);
                AssertContrast(theme, "Accent", background, 4.5);
                AssertContrast(theme, "ControlBorder", background, 3);
            }

            AssertContrast(theme, "OnAccent", "Accent", 4.5);
            AssertContrast(theme, "OnAccent", "AccentHover", 4.5);
            AssertContrast(theme, "Text", "AccentSoft", 4.5);
            foreach (var risk in new[] { "RiskNone", "RiskLow", "RiskMedium", "RiskHigh" })
            {
                AssertContrast(theme, risk, risk + "Soft", 4.5);
                AssertContrast(theme, risk, "Surface", 4.5);
                AssertContrast(theme, "Text", risk + "Soft", 4.5);
            }

            for (var i = 1; i <= 6; i++)
            {
                AssertContrast(theme, "Text", $"Tree{i}", 4.5);
            }
        }

        static IEnumerable<string> Keys(ResourceDictionary dictionary) => dictionary.Keys.Cast<string>().Order(StringComparer.Ordinal);
    });

    [Theory]
    [InlineData(AppTheme.System, true, false, EffectiveTheme.Light)]
    [InlineData(AppTheme.System, false, false, EffectiveTheme.Dark)]
    [InlineData(AppTheme.System, null, false, EffectiveTheme.Light)]
    [InlineData(AppTheme.Light, false, false, EffectiveTheme.Light)]
    [InlineData(AppTheme.Dark, true, false, EffectiveTheme.Dark)]
    [InlineData(AppTheme.Dark, true, true, EffectiveTheme.HighContrast)]
    public void Le_theme_suit_le_choix_puis_windows(AppTheme choice, bool? windowsLight, bool highContrast, EffectiveTheme expected) =>
        Assert.Equal(expected, ThemeManager.Resolve(choice, windowsLight, highContrast));

    [Fact]
    public Task Chaque_ecran_a_son_icone() => WpfHost.RunAsync(() =>
        Assert.All(ScreenCatalog.All, s => Assert.IsAssignableFrom<Geometry>(Application.Current.FindResource("Icon." + s.Icon))));

    [Fact]
    public async Task Une_seconde_instance_reveille_la_premiere()
    {
        var name = "PcOptimizer.Test." + Guid.NewGuid().ToString("N");
        using var first = SingleInstance.Acquire(name);
        var woken = new TaskCompletionSource();
        first.Listen(() => woken.TrySetResult());
        Assert.False(first.IsOwnedByOther);

        using var second = SingleInstance.Acquire(name);
        Assert.True(second.IsOwnedByOther);
        Assert.True(second.TryWakeOther());
        await woken.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static Task WithWindowAsync(Func<MainWindow, ShellViewModel, Task> test) => WpfHost.RunAsync(async () =>
    {
        var services = new FakeServices(FakePcs.Healthy);
        var settings = new AppSettingsService(services, services);
        using var theme = new ThemeManager(Application.Current, settings, services);
        var shell = ShellFactory.Create(services.ToAppServices(), settings);
        var window = new MainWindow { DataContext = shell, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        window.Show();
        await WpfHost.IdleAsync();
        try
        {
            await test(window, shell);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
        }
    });

    private static void PressEscape(Window window)
    {
        var target = (UIElement)FocusManager.GetFocusedElement(window);
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        });
    }

    private static T Find<T>(DependencyObject root)
        where T : DependencyObject => Descendants<T>(root).First();

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void AssertContrast(ResourceDictionary theme, string foreground, string background, double minimum)
    {
        var (a, b) = (Luminance(theme, foreground), Luminance(theme, background));
        var ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        Assert.True(ratio >= minimum, $"{foreground} sur {background} : {ratio:0.00}, minimum {minimum}.");
    }

    private static double Luminance(ResourceDictionary theme, string key)
    {
        var color = ((SolidColorBrush)theme["Brush." + key]).Color;
        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

        static double Channel(byte value)
        {
            var c = value / 255d;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
