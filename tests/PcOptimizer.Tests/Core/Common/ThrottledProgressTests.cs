using PcOptimizer.Core.Common;

namespace PcOptimizer.Tests.Core.Common;

public class ThrottledProgressTests
{
    [Fact]
    public void Limite_le_rythme_mais_transmet_la_derniere_valeur()
    {
        var time = new ManualTime();
        var received = new Recorder();
        using var progress = new ThrottledProgress<int>(received, TimeSpan.FromMilliseconds(100), time);

        for (var i = 1; i <= 50; i++)
        {
            progress.Report(i);
        }

        Assert.Equal([1], received.Values);
        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal([1, 50], received.Values);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 50], received.Values);
        progress.Report(51);
        Assert.Equal([1, 50, 51], received.Values);
    }

    [Fact]
    public void Fermeture_transmet_la_valeur_en_attente_puis_ignore_la_suite()
    {
        var received = new Recorder();
        var progress = new ThrottledProgress<int>(received, TimeSpan.FromMilliseconds(100), new ManualTime());
        progress.Report(1);
        progress.Report(2);
        progress.Dispose();
        progress.Report(3);
        progress.Dispose();
        Assert.Equal([1, 2], received.Values);
    }

    private sealed class Recorder : IProgress<int>
    {
        public List<int> Values { get; } = [];

        public void Report(int value) => Values.Add(value);
    }

    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan duration)
        {
            _ticks += duration.Ticks;
            foreach (var timer in _timers.ToList())
            {
                timer.FireIfDue(_ticks);
            }
        }

        private sealed class ManualTimer(ManualTime owner, TimerCallback callback) : ITimer
        {
            private long? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._ticks + dueTime.Ticks;
                return true;
            }

            public void FireIfDue(long now)
            {
                if (_due is { } due && due <= now)
                {
                    _due = null;
                    callback(null);
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
