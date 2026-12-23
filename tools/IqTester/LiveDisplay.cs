using System.Text;

namespace IqTester;

/// <summary>
/// A block of four console lines, redrawn in place and never scrolled: up to three lines for the tasks in progress (one per test
/// or download; a fourth task is summarised as "+N more") and one line for the latest message. Each redraw moves the cursor back
/// to the top of the block. Every line is cut to the current console width, read on each redraw and on a timer, so the block
/// follows a resized window. When no task is running the block is cleared, and messages print as plain lines. When output is
/// redirected nothing is drawn.
/// </summary>
public static class LiveDisplay
{
    /// <summary>The number of console lines the block uses.</summary>
    public const int Height = 4;

    private const int TaskRows = Height - 1;
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(250);
    private static readonly object Gate = new();
    private static readonly List<(string Id, string Text)> Tasks = [];
    private static string _message = string.Empty;
    private static bool _drawn;
    private static Timer? _timer;

    static LiveDisplay()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    /// <summary>Shows or updates the task with this id. The block is drawn when the first task appears.</summary>
    public static void SetTask(string id, string text)
    {
        lock (Gate)
        {
            var index = Tasks.FindIndex(task => task.Id == id);
            if (index >= 0)
            {
                Tasks[index] = (id, text);
            }
            else
            {
                Tasks.Add((id, text));
            }

            _timer ??= new Timer(_ => Redraw(), null, RedrawInterval, RedrawInterval);
            Redraw();
        }
    }

    /// <summary>Removes a finished task. When none is left, the block is cleared.</summary>
    public static void RemoveTask(string id)
    {
        lock (Gate)
        {
            Tasks.RemoveAll(task => task.Id == id);
            if (Tasks.Count == 0)
            {
                _timer?.Dispose();
                _timer = null;
                _message = string.Empty;
                Clear();
            }
            else
            {
                Redraw();
            }
        }
    }

    /// <summary>Shows a message on the block's last line while tasks run; with no task running it prints a plain line.</summary>
    public static void Message(string text)
    {
        lock (Gate)
        {
            if (Tasks.Count == 0 || Console.IsOutputRedirected)
            {
                Console.WriteLine(text);
                return;
            }

            _message = text;
            Redraw();
        }
    }

    /// <summary>Clears the block and stops the timer, for the end of the program.</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            _timer?.Dispose();
            _timer = null;
            Tasks.Clear();
            Clear();
        }
    }

    private static void Redraw()
    {
        lock (Gate)
        {
            if (Console.IsOutputRedirected || Tasks.Count == 0)
            {
                return;
            }

            var width = Math.Max(20, Width() - 1);
            var rows = Tasks.Count <= TaskRows
                ? Tasks.Select(task => task.Text).ToList()
                : Tasks.Take(TaskRows - 1).Select(task => task.Text)
                    .Append($"+{Tasks.Count - (TaskRows - 1)} more tasks").ToList();
            while (rows.Count < TaskRows)
            {
                rows.Add(string.Empty);
            }

            rows.Add(_message);
            var output = new StringBuilder();
            if (_drawn)
            {
                output.Append($"\x1b[{Height}A");
            }

            foreach (var row in rows)
            {
                output.Append("\r\x1b[2K").Append(Fit(row, width)).Append('\n');
            }

            Console.Write(output.ToString());
            _drawn = true;
        }
    }

    private static void Clear()
    {
        if (!_drawn)
        {
            return;
        }

        var output = new StringBuilder($"\x1b[{Height}A");
        for (var row = 0; row < Height; row++)
        {
            output.Append("\r\x1b[2K\n");
        }

        output.Append($"\x1b[{Height}A");
        Console.Write(output.ToString());
        _drawn = false;
        _message = string.Empty;
    }

    private static int Width()
    {
        try
        {
            return Console.WindowWidth;
        }
        catch (IOException)
        {
            return 80;
        }
    }

    private static string Fit(string text, int width) => text.Length > width ? text[..width] : text;
}
