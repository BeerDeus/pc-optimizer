namespace PcOptimizer.Core.Actions;

/// <summary>
/// Résultat d'une simulation : aucun fichier n'a été touché.
/// Le seul chemin vers l'exécution est <see cref="Confirm"/>, qui produit un <see cref="ConfirmedPlan{TPlan}"/>.
/// Les services n'acceptent que ce type : le compilateur interdit donc d'exécuter sans simuler ni confirmer.
/// </summary>
public sealed class Simulation<TPlan>
    where TPlan : class
{
    private int _confirmed;

    public Simulation(TPlan plan, ActionRecap recap, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(recap);
        Plan = plan;
        Recap = recap;
        Time = time ?? TimeProvider.System;
        CreatedAt = Time.GetUtcNow();
    }

    /// <summary>Au-delà, l'état du disque a pu changer : il faut refaire la simulation.</summary>
    public static TimeSpan Validity { get; } = TimeSpan.FromMinutes(30);

    public TPlan Plan { get; }

    public ActionRecap Recap { get; }

    public DateTimeOffset CreatedAt { get; }

    private TimeProvider Time { get; }

    /// <summary>À n'appeler qu'en réponse directe à un clic de l'utilisateur sur le récapitulatif.</summary>
    public ConfirmedPlan<TPlan> Confirm()
    {
        if (!Recap.CanConfirm)
        {
            throw new InvalidOperationException("Action bloquée : " + string.Join(" ", Recap.Blockers));
        }

        if (Time.GetUtcNow() - CreatedAt > Validity)
        {
            throw new PlanExpiredException();
        }

        if (Interlocked.Exchange(ref _confirmed, 1) != 0)
        {
            throw new InvalidOperationException("Cette simulation a déjà été confirmée.");
        }

        return new ConfirmedPlan<TPlan>(Plan, Recap, Time);
    }
}

/// <summary>Plan confirmé par l'utilisateur, utilisable une seule fois et pour une durée limitée.</summary>
public sealed class ConfirmedPlan<TPlan>
    where TPlan : class
{
    private readonly TPlan _plan;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _confirmedAt;
    private int _consumed;

    internal ConfirmedPlan(TPlan plan, ActionRecap recap, TimeProvider time)
    {
        _plan = plan;
        Recap = recap;
        _time = time;
        _confirmedAt = time.GetUtcNow();
    }

    public ActionRecap Recap { get; }

    /// <summary>Rend le plan à exécuter. Lève une exception au second appel ou après expiration.</summary>
    public TPlan Consume()
    {
        if (_time.GetUtcNow() - _confirmedAt > Simulation<TPlan>.Validity)
        {
            throw new PlanExpiredException();
        }

        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        {
            throw new InvalidOperationException("Ce plan a déjà été exécuté.");
        }

        return _plan;
    }
}

public sealed class PlanExpiredException()
    : InvalidOperationException("La simulation est trop ancienne. Relancez l'analyse avant de continuer.");
