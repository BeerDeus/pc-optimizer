namespace PcOptimizer.Windows.Startup;

/// <summary>Valeurs de Windows.ApplicationModel.StartupTaskState, telles qu'enregistrées par Windows.</summary>
internal enum PackagedStartupState
{
    Disabled = 0,
    DisabledByUser = 1,
    Enabled = 2,
    DisabledByPolicy = 3,
    EnabledByPolicy = 4,
}

internal static class PackagedStartup
{
    public const string StateValue = "State";
}
