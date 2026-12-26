using PcOptimizer.Core.Common;

namespace PcOptimizer.Core.Moving;

/// <summary>Avancement mesuré en octets réellement lus ou écrits, sans inonder l'interface de messages.</summary>
internal sealed class MoveProgress(IProgress<OperationProgress>? target)
{
    private const long IntervalMilliseconds = 100;

    private long _total;
    private long _done;
    private long _last = long.MinValue;
    private string _message = string.Empty;
    private string? _detail;

    public void Start(string message, long totalBytes)
    {
        _message = message;
        _detail = null;
        _total = totalBytes;
        _done = 0;
        Report(force: true);
    }

    public void Step(string message, string? detail = null)
    {
        _message = message;
        _detail = detail;
        Report(force: true);
    }

    public void Item(string detail)
    {
        _detail = detail;
        Report(force: false);
    }

    public void Add(long bytes)
    {
        _done += bytes;
        Report(force: false);
    }

    private void Report(bool force)
    {
        if (target is null)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (!force && _last != long.MinValue && now - _last < IntervalMilliseconds)
        {
            return;
        }

        _last = now;
        target.Report(new(_total > 0 ? Math.Clamp((double)_done / _total, 0, 1) : null, _message, _detail));
    }
}
