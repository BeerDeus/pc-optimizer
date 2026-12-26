using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcOptimizer.App.Services;
using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Logging;
using PcOptimizer.Core.Startup;

namespace PcOptimizer.App.ViewModels;

/// <summary>Un programme de la liste de démarrage.</summary>
public sealed class StartupItem(StartupEntry entry, Action<StartupItem> toggle) : ObservableObject
{
    public StartupEntry Entry { get; } = entry;

    public string Name => DisplayName(Entry);

    public string Publisher => string.IsNullOrWhiteSpace(Entry.Publisher) ? "Éditeur inconnu" : Entry.Publisher.Trim();

    public string Origin => Entry.Source switch
    {
        StartupSource.RegistryUser => "Votre session",
        StartupSource.RegistryMachine or StartupSource.RegistryMachine32 => "Toutes les sessions",
        StartupSource.FolderUser => "Votre dossier Démarrage",
        StartupSource.FolderMachine => "Dossier Démarrage commun",
        StartupSource.PackagedApp => "Application du Microsoft Store",
        _ => "Tâche planifiée",
    };

    /// <summary>« SecurityHealthSystray » s'affiche « Sécurité Windows ».</summary>
    public static string DisplayName(StartupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var path = entry.ExecutablePath;
        return ProgramNames.Find(path?[(path.LastIndexOf('\\') + 1)..]) ?? ProgramNames.Find(entry.Name) ?? entry.Name;
    }

    public string StateText => Entry.IsEnabled ? "Activé" : "Désactivé";

    /// <summary>Pourquoi l'interrupteur est grisé.</summary>
    public string? ProtectedReason => Entry.ProtectedReason;

    public bool CanChange => Entry.ProtectedReason is null;

    /// <summary>À lire avant de désactiver : ce que l'utilisateur perdrait.</summary>
    public string? Warning => CanChange && Entry.IsEnabled ? StartupProtection.FindWarning(Entry) : null;

    public string? MissingText => Entry.TargetMissing == true
        ? "Ce programme n'existe plus sur le disque : il a sans doute été désinstallé."
        : null;

    /// <summary>
    /// L'interrupteur demande un changement, il ne le fait pas : il garde sa position tant que Windows n'a pas confirmé.
    /// </summary>
    public bool IsOn
    {
        get => Entry.IsEnabled;
        set
        {
            if (value != Entry.IsEnabled)
            {
                toggle(this);
            }

            OnPropertyChanged();
        }
    }
}

public sealed partial class StartupViewModel : ScreenViewModel
{
    private static readonly StringComparer ByName = StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), ignoreCase: true);

    private readonly IStartupService _startup;
    private readonly IStartupIssues _issues;
    private readonly IDialogService _dialogs;
    private readonly ILocalLog _log;

    public StartupViewModel(IStartupService startup, IStartupIssues issues, IDialogService dialogs, ILocalLog log)
    {
        _startup = startup;
        _issues = issues;
        _dialogs = dialogs;
        _log = log;
    }

    public override string Title => "Démarrage";

    public override string Description =>
        "Les programmes qui se lancent avec Windows. En désactiver ne les désinstalle pas : vous pouvez les réactiver à tout moment.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    public partial IReadOnlyList<StartupItem> Items { get; private set; } = [];

    public bool HasItems => Items.Count > 0;

    [ObservableProperty]
    public partial string Summary { get; private set; } = "Lecture de la liste…";

    /// <summary>À la place de la liste : lecture en cours, liste vide ou illisible.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; } = "Lecture de la liste…";

    [ObservableProperty]
    public partial IReadOnlyList<ActionIssue> Issues { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsReading { get; private set; }

    public override Task ActivateAsync() => RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsReading = true;
        try
        {
            var entries = await _startup.ListAsync(CancellationToken.None);
            Items = [.. entries.OrderByDescending(e => e.IsEnabled).ThenBy(e => e.Name, ByName).Select(e => new StartupItem(e, i => _ = ToggleAsync(i)))];
            Issues = _issues.LastIssues;
            var enabled = entries.Count(e => e.IsEnabled);
            Summary = entries.Count == 0
                ? string.Empty
                : $"{DiagnosticTexts.Plural(enabled, "programme activé", "programmes activés")} sur {entries.Count}";
            Message = entries.Count == 0
                ? "Aucun programme ne se lance avec Windows. Il n'y a rien à alléger ici."
                : null;
        }
        catch (Exception e)
        {
            _log.Error("Lecture des programmes au démarrage", e);
            Items = [];
            Issues = [];
            Summary = string.Empty;
            Message = "La liste des programmes au démarrage n'a pas pu être lue. Rien n'a été modifié : vous pouvez réessayer.";
        }
        finally
        {
            IsReading = false;
        }
    }

    private bool CanRefresh() => !IsReading;

    private async Task ToggleAsync(StartupItem item)
    {
        Notice = null;
        var enable = !item.Entry.IsEnabled;
        try
        {
            var started = false;
            await _dialogs.ShowRecapAsync(
                RecapRequest.Create(
                    _startup.Simulate(item.Entry, enable),
                    enable ? "Activer" : "Désactiver",
                    (plan, _, token) => _startup.ExecuteAsync(plan, token)),
                () => started = true);
            if (started)
            {
                await RefreshAsync();
            }
        }
        catch (Exception e)
        {
            _log.Error("Changement au démarrage", e);
            ShowNotice(NoticeKind.Warning, "Ce changement n'a pas pu être préparé. Rien n'a été modifié.");
        }
    }
}
