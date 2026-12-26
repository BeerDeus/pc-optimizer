using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Shell;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Desktop;
using PcOptimizer.Core.Logging;

namespace PcOptimizer.App.ViewModels;

/// <summary>Fenêtre principale : navigation, écran affiché, opération en cours, récapitulatif modal, erreurs imprévues.</summary>
public sealed partial class ShellViewModel : ObservableObject, INavigationService, IDialogService
{
    private readonly FeatureSet _features;
    private readonly ILocationOpener _opener;
    private readonly ILocalLog _log;
    private readonly Dictionary<ScreenId, Func<ScreenViewModel>> _factories = [];
    private readonly Dictionary<ScreenId, ScreenViewModel> _screens = [];

    public ShellViewModel(FeatureSet features, OperationHost operation, ILocationOpener opener, ILocalLog log)
    {
        ArgumentNullException.ThrowIfNull(features);
        _features = features;
        _opener = opener;
        _log = log;
        Operation = operation;
    }

    public IReadOnlyList<ScreenInfo> Screens => _features.Screens;

    public OperationHost Operation { get; }

    [ObservableProperty]
    public partial ScreenInfo? SelectedScreen { get; set; }

    [ObservableProperty]
    public partial ScreenViewModel? CurrentScreen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial RecapViewModel? Dialog { get; private set; }

    public bool HasDialog => Dialog is not null;

    /// <summary>Erreur imprévue, visible depuis tous les écrans.</summary>
    [ObservableProperty]
    public partial NoticeViewModel? ErrorNotice { get; private set; }

    /// <summary>Une modification est en cours : fermer maintenant l'interromprait.</summary>
    public bool IsModifying => Dialog?.Stage == RecapStage.Running;

    /// <summary>À appeler pour chaque écran livré, avant <see cref="Navigate"/>.</summary>
    public void Register(ScreenId id, Func<ScreenViewModel> factory) => _factories[id] = factory;

    public bool CanNavigate(ScreenId id) => _features.Has(id) && _factories.ContainsKey(id);

    public void Navigate(ScreenId id)
    {
        if (CanNavigate(id) && !HasDialog)
        {
            SelectedScreen = ScreenCatalog.Get(id);
        }
    }

    public async Task<ExecutionReport?> ShowRecapAsync(RecapRequest request, Action? started = null)
    {
        if (HasDialog)
        {
            throw new InvalidOperationException("Un récapitulatif est déjà ouvert.");
        }

        var dialog = new RecapViewModel(request, _log, started);
        Dialog = dialog;
        try
        {
            return await dialog.Closed;
        }
        finally
        {
            Dialog = null;
        }
    }

    /// <summary>L'erreur a déjà été écrite dans le journal par l'appelant.</summary>
    public void ReportUnexpectedError() => ErrorNotice = new NoticeViewModel(
        NoticeKind.Warning,
        "Une erreur imprévue s'est produite. L'application reste utilisable. Le détail est dans le journal, qui reste sur ce PC.",
        "Ouvrir le dossier du journal",
        OpenLogs,
        () => ErrorNotice = null);

    [RelayCommand]
    private void NavigateByNumber(string? number)
    {
        if (int.TryParse(number, out var value) && Enum.IsDefined((ScreenId)value))
        {
            Navigate((ScreenId)value);
        }
    }

    partial void OnSelectedScreenChanged(ScreenInfo? value)
    {
        if (value is null || !_factories.TryGetValue(value.Id, out var factory))
        {
            return;
        }

        if (!_screens.TryGetValue(value.Id, out var screen))
        {
            _screens[value.Id] = screen = factory();
        }

        CurrentScreen = screen;
        _ = ActivateAsync(screen);
    }

    private async Task ActivateAsync(ScreenViewModel screen)
    {
        try
        {
            await screen.ActivateAsync();
        }
        catch (Exception e)
        {
            _log.Error($"Affichage de l'écran {screen.Title}", e);
            ReportUnexpectedError();
        }
    }

    private void OpenLogs()
    {
        try
        {
            _opener.OpenFolder(_log.DirectoryPath);
        }
        catch (Exception e)
        {
            _log.Error("Ouverture du dossier des journaux", e);
        }
    }
}
