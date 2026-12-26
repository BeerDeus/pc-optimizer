namespace PcOptimizer.Core.Common;

/// <summary>
/// Limite le rythme des mises à jour d'affichage : un scan peut en produire des milliers par seconde.
/// La dernière valeur reçue finit toujours par être transmise, sinon l'écran resterait en retard pendant une étape longue.
/// </summary>
public sealed class ThrottledProgress<T> : IProgress<T>, IDisposable
{
    /// <summary>Environ 15 mises à jour par seconde.</summary>
    public static TimeSpan DefaultInterval { get; } = TimeSpan.FromMilliseconds(66);

    private readonly IProgress<T> _target;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly ITimer _timer;
    private readonly Lock _gate = new();
    private long? _lastSent;
    private T _pending = default!;
    private bool _hasPending;
    private bool _disposed;

    public ThrottledProgress(IProgress<T> target, TimeSpan? interval = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _time = time ?? TimeProvider.System;
        _interval = interval ?? DefaultInterval;
        _timer = _time.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Report(T value)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var remaining = _lastSent is { } last ? _interval - _time.GetElapsedTime(last) : TimeSpan.Zero;
            if (remaining > TimeSpan.Zero)
            {
                if (!_hasPending)
                {
                    _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                }

                _pending = value;
                _hasPending = true;
                return;
            }

            Send(value);
        }
    }

    /// <summary>Transmet la valeur en attente, puis ignore les suivantes.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_hasPending)
            {
                Send(_pending);
            }

            _disposed = true;
        }

        _timer.Dispose();
    }

    private void Flush()
    {
        lock (_gate)
        {
            if (_hasPending && !_disposed)
            {
                Send(_pending);
            }
        }
    }

    private void Send(T value)
    {
        _hasPending = false;
        _pending = default!;
        _lastSent = _time.GetTimestamp();
        _target.Report(value);
    }
}
