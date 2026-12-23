using System.Diagnostics;
using System.Globalization;
using TNagy.AIRuntime;

namespace IqTester;

/// <summary>
/// The progress of one model's test, shown as one task line in the <see cref="LiveDisplay"/>: the bar, questions done, answers
/// right so far, elapsed time and the time left by the pace so far. The line is removed when <see cref="Finish"/> is called.
/// </summary>
public sealed class ConsoleProgress
{
    private const int BarWidth = 30;
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(200);

    private readonly object _gate = new();
    private readonly string _id = Guid.NewGuid().ToString();
    private readonly string _label;
    private readonly int _total;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _done;
    private int _right;
    private TimeSpan _lastDraw = -RedrawInterval;

    public ConsoleProgress(string label, int total)
    {
        _label = label;
        _total = Math.Max(total, 1);
    }

    /// <summary>Counts one answered question; <paramref name="correct"/> says whether it was right.</summary>
    public void Report(bool correct)
    {
        lock (_gate)
        {
            _done++;
            if (correct)
            {
                _right++;
            }

            var now = _clock.Elapsed;
            if (_done == _total || now - _lastDraw >= RedrawInterval)
            {
                _lastDraw = now;
                Draw();
            }
        }
    }

    /// <summary>Removes the task line from the display.</summary>
    public void Finish()
    {
        lock (_gate)
        {
            LiveDisplay.RemoveTask(_id);
        }
    }

    private void Draw()
    {
        var fraction = (double)_done / _total;
        var filled = (int)Math.Round(fraction * BarWidth);
        var bar = new string('█', filled) + new string('░', BarWidth - filled);
        var elapsed = _clock.Elapsed;
        var left = _done == 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(elapsed.TotalSeconds * (_total - _done) / _done);
        LiveDisplay.SetTask(_id, $"{_label,-40} [{bar}] {_done,3}/{_total} {fraction,5:P0}  right {_right,3}  elapsed {elapsed:mm\\:ss}  left {left:mm\\:ss}");
    }
}

/// <summary>Writes a timestamped message: on the display's last line while tasks run, otherwise as a plain line.</summary>
public static class ConsoleLog
{
    public static void Line(string text) => LiveDisplay.Message($"{DateTime.Now:HH:mm:ss}  {text}");
}

/// <summary>
/// The progress of one model's download, shown as one task line in the <see cref="LiveDisplay"/>: the bar, the percentage, the
/// status Ollama reports and the bytes so far against the total. The line is removed when <see cref="Finish"/> is called.
/// </summary>
public sealed class DownloadProgress
{
    private const int BarWidth = 30;
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(200);

    private readonly object _gate = new();
    private readonly string _id = Guid.NewGuid().ToString();
    private readonly string _label;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _lastDraw = -RedrawInterval;
    private PullProgress? _last;

    public DownloadProgress(string label)
    {
        _label = label;
    }

    /// <summary>Shows one progress report from the provider's pull.</summary>
    public void Report(PullProgress progress)
    {
        lock (_gate)
        {
            _last = progress;
            var now = _clock.Elapsed;
            if (progress.IsComplete || now - _lastDraw >= RedrawInterval)
            {
                _lastDraw = now;
                Draw();
            }
        }
    }

    /// <summary>Removes the task line from the display.</summary>
    public void Finish()
    {
        lock (_gate)
        {
            LiveDisplay.RemoveTask(_id);
        }
    }

    private void Draw()
    {
        var progress = _last;
        var fraction = Math.Clamp(progress?.Fraction ?? 0, 0, 1);
        var filled = (int)Math.Round(fraction * BarWidth);
        var bar = new string('█', filled) + new string('░', BarWidth - filled);
        var percent = progress?.Fraction is { } f ? f.ToString("P0", CultureInfo.InvariantCulture) : "  -";
        var status = progress?.Status ?? "starting";
        var size = progress?.Total is { } total and > 0
            ? $"{Size(progress.Completed ?? 0)} / {Size(total)}"
            : string.Empty;
        LiveDisplay.SetTask(_id, $"{_label,-40} [{bar}] {percent,5}  {status,-24} {size}");
    }

    private static string Size(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1_000_000_000.0:0.00} GB"
        : $"{bytes / 1_000_000.0:0.0} MB";
}
