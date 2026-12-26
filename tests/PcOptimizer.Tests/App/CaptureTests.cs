using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcOptimizer.App;
using PcOptimizer.App.Composition;
using PcOptimizer.App.Controls;
using PcOptimizer.App.Infrastructure;
using PcOptimizer.App.Services;
using PcOptimizer.App.Shell;
using PcOptimizer.App.ViewModels;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Elevation;
using PcOptimizer.Core.Settings;
using PcOptimizer.Tests.App.Support;

namespace PcOptimizer.Tests.App;

/// <summary>
/// Images de la vraie fenêtre, avec des données fictives, dans le dossier PCOPT_CAPTURES.
/// Échoue si une liaison XAML est cassée ou si le rendu n'a pas la taille demandée.
/// </summary>
[Trait("Category", "Captures")]
public class CaptureTests
{
    private const double MaxHeight = 6000;

    private static readonly Dictionary<string, Scene> Scenes = new()
    {
        ["01-accueil-avant-analyse"] = new(FakePcs.SlowAndFull),
        ["02-accueil-apres-analyse"] = new(FakePcs.SlowAndFull, AnalyzeAsync),
        ["03-accueil-pc-sain"] = new(FakePcs.Healthy, AnalyzeAsync, Setup: s => s.IsElevated = true),
        ["04-accueil-disque-en-panne"] = new(FakePcs.FailingDisk),
        ["05-accueil-analyse-en-cours"] = new(FakePcs.SlowAndFull, StartAnalysisAsync, Pending: true),
        ["06-accueil-disques-illisibles"] = new(FakePcs.Healthy, Setup: s => s.StorageError = new IOException("Lecture impossible")),
        ["07-accueil-fenetre-minimale"] = new(FakePcs.SlowAndFull, AnalyzeAsync, 880, 600, 2),
        ["10-diagnostic-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.Diagnostic)),
        ["11-diagnostic-en-cours"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Diagnostic), StartAnalysisAsync), Pending: true),
        ["12-diagnostic-disque-lent"] = new(FakePcs.SlowAndFull, Then(AnalyzeAsync, Show(ScreenId.Diagnostic))),
        ["13-diagnostic-pc-sain"] = new(FakePcs.Healthy, Then(AnalyzeAsync, Show(ScreenId.Diagnostic))),
        ["14-diagnostic-disque-en-panne"] = new(FakePcs.FailingDisk, Then(AnalyzeAsync, Show(ScreenId.Diagnostic), ExpandAllAsync)),
        ["09-accueil-petit-ecran"] = new(FakePcs.FailingDisk, Width: 960, Height: 490, Scale: 2),
        ["15-diagnostic-fenetre-minimale"] = new(FakePcs.SlowAndFull, Then(AnalyzeAsync, Show(ScreenId.Diagnostic)), 880, 600, 2),
        ["16-diagnostic-accord-refuse"] = new(
            FakePcs.SlowAndFull,
            Then(AnalyzeAsync, Show(ScreenId.Diagnostic), DeclineElevationAsync),
            Setup: s => s.ElevatedStatus = ElevatedStatus.Declined),
        ["20-parametres"] = new(FakePcs.Healthy, Show(ScreenId.Settings)),
        ["60-espace-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.DiskSpace)),
        ["61-espace-en-cours"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), StartAnalysisAsync), Pending: true),
        ["62-espace-carte"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, SelectLargestTileAsync)),
        ["63-espace-liste"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, OpenLargestFolderAsListAsync)),
        ["67-espace-dossiers"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, SelectTab(1), SelectWindowsRowAsync)),
        ["64-espace-anciens"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, SelectTab(3))),
        ["65-espace-doublons"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, FindDuplicatesAsync, SelectTab(4))),
        ["66-espace-fenetre-minimale"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.DiskSpace), AnalyzeAsync, SelectLargestTileAsync), 880, 600, 2),
        ["70-nettoyage-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.Cleanup)),
        ["71-nettoyage-en-cours"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Cleanup), StartAnalysisAsync), Pending: true, Setup: HoldCleanup),
        ["72-nettoyage-selection"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Cleanup), AnalyzeAsync)),
        ["73-nettoyage-mesure-administrateur"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, ExpandAllAsync)),
        ["74-nettoyage-fenetre-minimale"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Cleanup), AnalyzeAsync), 880, 600, 2),
        ["08-accueil-deplacement-interrompu"] = new(FakePcs.SlowAndFull, Setup: s => s.Moves.Jobs.Add(FakeMoves.Interrupted)),
        ["80-deplacement-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.Move)),
        ["81-deplacement-choix"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Move), ChooseMoveAsync)),
        ["82-deplacement-ouverts"] = new(
            FakePcs.SlowAndFull,
            Then(Show(ScreenId.Move), ExpandAllAsync),
            Setup: s => s.Moves.Jobs.AddRange([FakeMoves.Awaiting, FakeMoves.Interrupted, FakeMoves.Deleting, FakeMoves.Damaged])),
        ["83-deplacement-recapitulatif"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Move), ChooseMoveAsync, PrepareMoveAsync)),
        ["84-deplacement-confirmation"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Move), FinalizeMoveAsync), Setup: s => s.Moves.Jobs.Add(FakeMoves.Awaiting)),
        ["85-deplacement-fermeture"] = new(FakePcs.SlowAndFull, CloseWhileMovingAsync),
        ["86-deplacement-fenetre-minimale"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Move), ChooseMoveAsync), 880, 600, 2),
        ["90-demarrage"] = new(FakePcs.SlowAndFull, Then(Show(ScreenId.Startup), ExpandAllAsync)),
        ["91-demarrage-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.Startup), Setup: s => s.Startup.Entries = []),
        ["92-demarrage-fenetre-minimale"] = new(FakePcs.SlowAndFull, Show(ScreenId.Startup), 880, 600, 2),
        ["95-historique-vide"] = new(FakePcs.SlowAndFull, Show(ScreenId.History)),
        ["96-historique"] = new(FakePcs.SlowAndFull, Show(ScreenId.History), Setup: FillHistory),
        ["97-historique-illisible"] = new(FakePcs.SlowAndFull, Show(ScreenId.History), Setup: s => s.History.LoadError = new IOException("Lecture impossible")),
        ["98-historique-fenetre-minimale"] = new(FakePcs.SlowAndFull, Show(ScreenId.History), 880, 600, 2, Setup: FillHistory),
        ["30-recapitulatif-demarrage"] = new(FakePcs.Healthy, Then(Show(ScreenId.Startup), ToggleSpotifyAsync)),
        ["31-recapitulatif-nettoyage"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, SelectRiskyAsync, CleanAsync)),
        ["32-recapitulatif-bloque"] = new(FakePcs.FailingSystemDisk, Then(Show(ScreenId.Cleanup), AnalyzeAsync, CleanAsync)),
        ["33-recapitulatif-en-cours"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, SelectTemporaryAsync, CleanAsync, ConfirmAndHoldAsync)),
        ["34-recapitulatif-resultat"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, CleanAsync, ConfirmAsync)),
        ["35-recapitulatif-refuse"] = new(
            FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, SelectOnlyRiskyAsync, CleanAsync, ConfirmAsync), Setup: s => s.Real!.Declines = true),
        ["36-recapitulatif-fenetre-minimale"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, SelectRiskyAsync, CleanAsync), 880, 600, 2),
        ["37-recapitulatif-petit-ecran"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, SelectRiskyAsync, CleanAsync), 960, 490, 2),
        ["38-recapitulatif-erreur"] = new(FakePcs.Healthy, FailRecapAsync),
        ["39-recapitulatif-veille-prolongee"] = new(FakePcs.Healthy, Then(Show(ScreenId.Cleanup), HibernateAsync)),
    };

    public static TheoryData<string, EffectiveTheme> All
    {
        get
        {
            var data = new TheoryData<string, EffectiveTheme>();
            foreach (var name in Scenes.Keys)
            {
                data.Add(name, EffectiveTheme.Light);
                data.Add(name, EffectiveTheme.Dark);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(All))]
    public Task Ecran(string name, EffectiveTheme theme) => WpfHost.RunAsync(async () =>
    {
        var scene = Scenes[name];
        using var context = await OpenAsync(scene, theme);
        await context.SaveAsync(name, theme, longVersion: true);
    });

    [Fact]
    public Task Contraste_eleve() => WpfHost.RunAsync(async () =>
    {
        // Les couleurs viennent alors de Windows : une seule variante.
        var scenes = new Dictionary<string, Func<Context, Task>>
        {
            ["40-contraste-eleve-diagnostic"] = Then(AnalyzeAsync, Show(ScreenId.Diagnostic)),
            ["41-contraste-eleve-espace"] = Then(Show(ScreenId.DiskSpace), AnalyzeAsync, SelectLargestTileAsync),
            ["42-contraste-eleve-espace-liste"] = Then(Show(ScreenId.DiskSpace), AnalyzeAsync, OpenLargestFolderAsListAsync),
            ["43-contraste-eleve-nettoyage"] = Then(Show(ScreenId.Cleanup), AnalyzeAsync),
            ["44-contraste-eleve-recapitulatif"] = Then(Show(ScreenId.Cleanup), AnalyzeAsync, MeasureAsync, SelectRiskyAsync, CleanAsync),
            ["45-contraste-eleve-deplacement"] = Then(Show(ScreenId.Move), ChooseMoveAsync),
        };
        foreach (var (name, arrange) in scenes)
        {
            using var context = await OpenAsync(new Scene(FakePcs.SlowAndFull, arrange), EffectiveTheme.HighContrast);
            await context.SaveAsync(name, EffectiveTheme.HighContrast, longVersion: false);
        }
    });

    [Theory]
    [InlineData(EffectiveTheme.Light)]
    [InlineData(EffectiveTheme.Dark)]
    public Task Composants(EffectiveTheme theme) => WpfHost.RunAsync(async () =>
    {
        ThemeManager.ApplyDictionary(Application.Current, theme);
        Motion.IsReduced = true;
        var gallery = new ComponentGallery();
        var content = (FrameworkElement)gallery.Content;
        gallery.Content = null;
        content.Width = gallery.Width;
        gallery.Content = new Canvas { Children = { content } };
        gallery.Show();
        await WpfHost.IdleAsync();
        Save(content, "50-composants", theme, 1.5);
        gallery.Close();
    });

    /// <summary>Sans ce contrôle, une panne du détecteur ferait passer toutes les captures.</summary>
    [Fact]
    public async Task Une_liaison_cassee_fait_echouer_la_capture()
    {
        var error = await Record.ExceptionAsync(() => WpfHost.RunAsync(() =>
        {
            var text = new TextBlock { DataContext = "test" };
            text.SetBinding(TextBlock.TextProperty, "ProprieteInexistante");
        }));
        Assert.Contains("ProprieteInexistante", Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(error).Message, StringComparison.Ordinal);
    }

    private static async Task<Context> OpenAsync(Scene scene, EffectiveTheme theme)
    {
        var services = new FakeServices(scene.Pc)
        {
            CollectGate = scene.Pending ? new TaskCompletionSource() : null,
            ScanGate = scene.Pending ? new TaskCompletionSource() : null,
            Initial = new AppSettings { ReduceMotion = true, Theme = theme == EffectiveTheme.Dark ? AppTheme.Dark : AppTheme.Light },
        };
        services.Real = new RealServices(services);
        scene.Setup?.Invoke(services);
        var app = services.ToAppServices();
        var settings = new AppSettingsService(services, services);
        var manager = new ThemeManager(Application.Current, settings, services);
        ThemeManager.ApplyDictionary(Application.Current, theme);
        var shell = ShellFactory.Create(app, settings);

        var window = new MainWindow
        {
            DataContext = shell,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = 0,
            Top = 0,
        };

        // Windows limite une fenêtre à la taille de l'écran, et celui de la CI est plus petit que nos captures.
        // Le contenu réel reste dans sa fenêtre, mais posé sur un support qui ne borne pas sa taille.
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.Width = scene.Width;
        root.Height = scene.Height;

        // La position de la souris ne doit pas laisser une ligne survolée au hasard.
        root.IsHitTestVisible = false;
        window.Content = new Canvas { Children = { root } };
        window.Show();
        var context = new Context(services, shell, window, root, manager, scene);
        await WpfHost.IdleAsync();
        if (scene.Arrange is { } arrange)
        {
            await arrange(context);
        }

        await WpfHost.IdleAsync();
        return context;
    }

    private static void Save(FrameworkElement content, string name, EffectiveTheme theme, double scale)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(content.ActualWidth * scale),
            (int)Math.Ceiling(content.ActualHeight * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(content);
        var directory = Environment.GetEnvironmentVariable("PCOPT_CAPTURES") is { Length: > 0 } chosen
            ? chosen
            : Path.Join(Path.GetTempPath(), "pcopt-captures");
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Join(directory, $"{name}-{(theme == EffectiveTheme.Dark ? "sombre" : "clair")}.png"));
        encoder.Save(stream);
    }

    private static Func<Context, Task> Show(ScreenId screen) => async context =>
    {
        context.Shell.Navigate(screen);
        await WpfHost.IdleAsync();
    };

    private static Func<Context, Task> Then(params Func<Context, Task>[] steps) => async context =>
    {
        foreach (var step in steps)
        {
            await step(context);
        }
    };

    private static async Task AnalyzeAsync(Context context)
    {
        context.Shell.CurrentScreen!.PrimaryAction!.Command.Execute(null);
        await WaitUntilAsync(() => !context.Shell.Operation.IsRunning);
    }

    private static async Task StartAnalysisAsync(Context context)
    {
        context.Shell.CurrentScreen!.PrimaryAction!.Command.Execute(null);
        await WaitUntilAsync(() => context.Shell.Operation.PercentText is not null);
    }

    private static async Task MeasureAsync(Context context)
    {
        var screen = (CleanupViewModel)context.Shell.CurrentScreen!;
        await screen.MeasureCommand.ExecuteAsync(null);
        screen.SelectRecommendedCommand.Execute(null);
        await WpfHost.IdleAsync();
    }

    private static async Task ChooseMoveAsync(Context context)
    {
        var screen = (MoveViewModel)context.Shell.CurrentScreen!;
        await WaitUntilAsync(() => screen.KnownFolders.Count > 0);
        screen.SelectedKnownFolder = screen.KnownFolders.Single(f => f.Folder.Id == PcOptimizer.Core.Moving.KnownFolderId.Videos);
        screen.SelectedTarget = screen.Targets[0];
        await WpfHost.IdleAsync();
    }

    private static async Task PrepareMoveAsync(Context context)
    {
        ((MoveViewModel)context.Shell.CurrentScreen!).PrepareCommand.Execute(null);
        await WaitUntilAsync(() => context.Shell.HasDialog);
    }

    private static async Task FinalizeMoveAsync(Context context)
    {
        var screen = (MoveViewModel)context.Shell.CurrentScreen!;
        screen.FinalizeCommand.Execute(screen.OpenJobs[0]);
        await WaitUntilAsync(() => context.Shell.HasDialog);
    }

    private static async Task CloseWhileMovingAsync(Context context)
    {
        await OpenRecapAsync(context, Recaps.Running(context.Release) with { InterruptionText = "Vous pouvez fermer sans rien perdre : le déplacement s'arrêtera, vos fichiers d'origine resteront en place, et PC Optimizer vous proposera de le reprendre à la prochaine ouverture." });
        context.Shell.Dialog!.ConfirmCommand.Execute(null);
        await WaitUntilAsync(() => context.Shell.Dialog.Operation.PercentText is not null);
        context.Window.Close();
    }

    private static void HoldCleanup(FakeServices services)
    {
        // Le vrai service irait trop vite pour être photographié.
        services.Real = null;
        services.Cleanup.Gate = services.CollectGate;
    }

    private static void FillHistory(FakeServices services)
    {
        services.History.Entries.AddRange(FakeHistory.Samples);
        services.Moves.Jobs.Add(FakeMoves.Awaiting);
    }

    private static Task SelectLargestTileAsync(Context context)
    {
        var map = Descendants<Treemap>(context.Window).Single();
        map.SelectedTile = map.Tiles[0];
        return WpfHost.IdleAsync();
    }

    private static Task OpenLargestFolderAsListAsync(Context context)
    {
        var screen = (DiskSpaceViewModel)context.Shell.CurrentScreen!;
        screen.ToggleViewCommand.Execute(null);
        screen.OpenFolderCommand.Execute(screen.Contents[0].Folder);
        screen.OpenFolderCommand.Execute(screen.Contents[0].Folder);
        screen.SelectedContent = screen.Contents[1];
        return WpfHost.IdleAsync();
    }

    private static async Task SelectWindowsRowAsync(Context context)
    {
        var screen = (DiskSpaceViewModel)context.Shell.CurrentScreen!;
        screen.SelectedRow = screen.Folders.First(f => !f.CanMove);
        await WpfHost.IdleAsync();
    }

    private static Task FindDuplicatesAsync(Context context) =>
        ((DiskSpaceViewModel)context.Shell.CurrentScreen!).FindDuplicatesCommand.ExecuteAsync(null);

    private static Func<Context, Task> SelectTab(int index) => async context =>
    {
        Descendants<TabControl>(context.Window).Single().SelectedIndex = index;
        await WpfHost.IdleAsync();
    };

    private static async Task DeclineElevationAsync(Context context)
    {
        await ((DiagnosticViewModel)context.Shell.CurrentScreen!).ReadMoreCommand.ExecuteAsync(null);
    }

    private static async Task ExpandAllAsync(Context context)
    {
        foreach (var expander in Descendants<Expander>(context.Window))
        {
            expander.IsExpanded = true;
        }

        await WpfHost.IdleAsync();
    }

    private static Task OpenRecapAsync(Context context, RecapRequest request)
    {
        _ = context.Shell.ShowRecapAsync(request);
        return WpfHost.IdleAsync();
    }

    private static async Task ToggleSpotifyAsync(Context context)
    {
        await WaitUntilAsync(() => ((StartupViewModel)context.Shell.CurrentScreen!).Items.Any());
        ((StartupViewModel)context.Shell.CurrentScreen!).Items.Single(i => i.Name == "Spotify").IsOn = false;
        await WaitUntilAsync(() => context.Shell.HasDialog);
    }

    private static async Task HibernateAsync(Context context)
    {
        ((CleanupViewModel)context.Shell.CurrentScreen!).ChangeHibernationCommand.Execute(null);
        await WaitUntilAsync(() => context.Shell.HasDialog);
    }

    private static Task SelectRiskyAsync(Context context) =>
        SelectAsync(context, id => id is CleanupCategoryId.UserTemp or CleanupCategoryId.WindowsTemp or CleanupCategoryId.BrowserCache or CleanupCategoryId.RecycleBin
            or CleanupCategoryId.WindowsOld or CleanupCategoryId.ComponentStore);

    private static Task SelectOnlyRiskyAsync(Context context) => SelectAsync(context, id => id == CleanupCategoryId.ComponentStore);

    private static Task SelectTemporaryAsync(Context context) => SelectAsync(context, id => id is CleanupCategoryId.UserTemp or CleanupCategoryId.Thumbnails);

    private static Task SelectAsync(Context context, Func<CleanupCategoryId, bool> isWanted)
    {
        foreach (var row in ((CleanupViewModel)context.Shell.CurrentScreen!).Rows)
        {
            row.IsSelected = isWanted(row.Category.Id);
        }

        return WpfHost.IdleAsync();
    }

    private static async Task CleanAsync(Context context)
    {
        ((CleanupViewModel)context.Shell.CurrentScreen!).CleanCommand.Execute(null);
        await WaitUntilAsync(() => context.Shell.HasDialog);
    }

    private static async Task ConfirmAsync(Context context)
    {
        context.Shell.Dialog!.IsAcknowledged = true;
        await context.Shell.Dialog.ConfirmCommand.ExecuteAsync(null);
    }

    private static async Task ConfirmAndHoldAsync(Context context)
    {
        context.Services.Real!.DeletionGate = context.DeletionGate;
        context.Shell.Dialog!.IsAcknowledged = true;
        context.Shell.Dialog.ConfirmCommand.Execute(null);
        await WaitUntilAsync(() => context.Shell.Dialog.Operation.PercentText is not null);
    }

    private static async Task FailRecapAsync(Context context)
    {
        await OpenRecapAsync(context, Recaps.Failing);
        await context.Shell.Dialog!.ConfirmCommand.ExecuteAsync(null);
    }

    /// <summary>Le défilement de l'écran affiché, et non celui de la navigation ou d'une liste.</summary>
    private static ScrollViewer Page(MainWindow window) =>
        Descendants<ScrollViewer>((DependencyObject)window.FindName("ScreenArea")).First(s => s.IsVisible);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var limit = Environment.TickCount64 + 20_000;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < limit, "État attendu jamais atteint.");
            await Task.Delay(20);
        }
    }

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

    private sealed record Scene(
        FakePc Pc,
        Func<Context, Task>? Arrange = null,
        double Width = 1180,
        double Height = 760,
        double Scale = 1.5,
        bool Pending = false,
        Action<FakeServices>? Setup = null);

    private sealed class Context(FakeServices services, ShellViewModel shell, MainWindow window, FrameworkElement root, ThemeManager theme, Scene scene) : IDisposable
    {
        public FakeServices Services => services;

        public ManualResetEventSlim DeletionGate { get; } = new();

        public ShellViewModel Shell => shell;

        public MainWindow Window => window;

        /// <summary>Débloque l'opération suspendue pour la capture.</summary>
        public TaskCompletionSource Release { get; } = new();

        public async Task SaveAsync(string name, EffectiveTheme current, bool longVersion)
        {
            Assert.Equal(new Size(scene.Width, scene.Height), new Size(Math.Round(root.ActualWidth), Math.Round(root.ActualHeight)));
            Save(root, name, current, scene.Scale);
            if (!longVersion || shell.HasDialog)
            {
                return;
            }

            var hidden = Page(window).ScrollableHeight;
            if (hidden < 1)
            {
                return;
            }

            // Seule la page grandit : une liste garde sa hauteur et son propre défilement.
            // Les parties repliées ou virtualisées n'apparaissent qu'une fois la place disponible.
            for (var i = 0; i < 6 && hidden >= 1; i++)
            {
                root.Height = Math.Min(MaxHeight, root.Height + Math.Ceiling(hidden));
                await WpfHost.IdleAsync();
                hidden = Page(window).ScrollableHeight;
            }

            Assert.True(hidden < 1, "La version longue ne montre pas toute la page.");
            Save(root, name + "-longue", current, scene.Scale);
        }

        public void Dispose()
        {
            services.CollectGate?.TrySetResult();
            DeletionGate.Set();
            services.ScanGate?.TrySetResult();
            Release.TrySetResult();
            theme.Dispose();
            window.DataContext = null;
            window.Close();
        }
    }
}

internal static class Recaps
{
    private const long Mo = 1024 * 1024;

    public static RecapRequest Reversible => Create(
        new ActionRecap
        {
            Title = "Désactiver Spotify au démarrage",
            Description = "Spotify ne se lancera plus tout seul avec Windows. Vous pourrez toujours l'ouvrir vous-même.",
            Lines = [new("Programme", "Spotify"), new("Éditeur", "Spotify AB")],
            Reversibility = Reversibility.Reversible,
            Risk = RiskLevel.None,
        },
        "Désactiver Spotify");

    public static RecapRequest Irreversible
    {
        get
        {
            return Build(true);

            static RecapRequest Build(bool restorePoint) => RecapRequest.Create(
                new Simulation<object>(new object(), new ActionRecap
                {
                    Title = "Supprimer 3,2 Go de fichiers",
                    Description = "Les fichiers ci-dessous seront supprimés du disque C:, sans passer par la Corbeille.",
                    Lines =
                    [
                        new("Fichiers temporaires de plus de 7 jours", "1,9 Go"),
                        new("Corbeille", "1,1 Go", RiskLevel.Medium),
                        new("Cache des mises à jour de Windows", "212 Mo", RiskLevel.Low),
                    ],
                    EstimatedGainBytes = 3277 * Mo,
                    Reversibility = Reversibility.Irreversible,
                    Risk = RiskLevel.Medium,
                    RequiresElevation = true,
                    SuggestRestorePoint = true,
                    Warnings = ["La Corbeille contient 48 éléments. Vérifiez qu'il n'y a rien à récupérer avant de continuer."],
                }),
                "Supprimer 3,2 Go",
                NeverAsync,
                restorePoint,
                (value, _) => Task.FromResult(Build(value)));
        }
    }

    public static RecapRequest Blocked => Create(
        new ActionRecap
        {
            Title = "Déplacer le dossier Vidéos vers D:",
            Description = "Le dossier serait copié, vérifié, puis l'original supprimé après votre confirmation.",
            Lines = [new("Taille", "86 Go"), new("Fichiers", "1 204")],
            Risk = RiskLevel.High,
            Reversibility = Reversibility.Reversible,
            Blockers =
            [
                "Le disque qui contient D: annonce une panne. Y copier vos fichiers les mettrait en danger.",
                "Il manque 12 Go sur D:.",
            ],
        },
        "Déplacer 86 Go");

    public static RecapRequest Finished => Create(
        CleaningRecap,
        "Supprimer 1,9 Go",
        (_, _) => Task.FromResult(new ExecutionReport
        {
            Title = "Nettoyage terminé",
            Outcome = ActionOutcome.Partial,
            Summary = "2 318 fichiers temporaires ont été supprimés. 3 étaient en cours d'utilisation et ont été laissés en place.",
            FreedBytes = 1840 * Mo,
            ProcessedCount = 2318,
            Issues =
            [
                new("Journal de l'antivirus", "Utilisé par un autre programme"),
                new("Installation d'imprimante", "Modifié il y a moins de 7 jours"),
                new("Mise à jour de Chrome", "Utilisé par un autre programme"),
            ],
            Verification = new(VerificationState.Verified, "Vérifié : les fichiers supprimés ne sont plus sur le disque."),
        }));

    public static RecapRequest Failing => Create(
        CleaningRecap, "Supprimer 1,9 Go", (_, _) => throw new IOException("Échec fictif"));

    private static ActionRecap CleaningRecap => new()
    {
        Title = "Supprimer les fichiers temporaires",
        Description = "Les fichiers temporaires de plus de 7 jours seront supprimés.",
        EstimatedGainBytes = 1946 * Mo,
        Reversibility = Reversibility.Regenerated,
    };

    public static RecapRequest Running(TaskCompletionSource release) => Create(CleaningRecap, "Supprimer 1,9 Go", async (progress, token) =>
    {
        progress.Report(new OperationProgress(0.63, "Suppression des fichiers temporaires", $"{Format.Count(1460)} sur {Format.Count(2318)}"));
        await release.Task.WaitAsync(token);
        return new ExecutionReport
        {
            Title = "Nettoyage terminé",
            Outcome = ActionOutcome.Succeeded,
            Summary = "Terminé.",
            Verification = new(VerificationState.Verified, "Vérifié."),
        };
    });

    public static RecapRequest Create(ActionRecap recap, string label, RecapExecution? execute = null) => RecapRequest.Create(
        new Simulation<object>(new object(), recap),
        label,
        execute is null
            ? NeverAsync
            : (confirmed, progress, token) =>
            {
                confirmed.Consume();
                return execute(progress, token);
            });

    private static Task<ExecutionReport> NeverAsync(ConfirmedPlan<object> plan, IProgress<OperationProgress> progress, CancellationToken token) =>
        throw new InvalidOperationException("Cette action ne doit pas être exécutée.");
}
