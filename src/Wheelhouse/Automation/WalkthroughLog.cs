using System.IO;
using System.Text;

namespace Wheelhouse.Automation;

/// The walkthrough's <c>log.txt</c>: <c>PASS name</c> or <c>FAIL name — detail</c> per check,
/// <c>STEP …</c> progress lines, and <c>DONE elements=N failures=M</c> last. Every line is flushed
/// straight away, so a crash still leaves everything up to that point. Safe to use from any thread
/// (the watchdog writes from a timer thread).
sealed class WalkthroughLog
{
    readonly object _gate = new();
    readonly StreamWriter? _writer;
    bool _done;

    public WalkthroughLog(string path)
    {
        try
        {
            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Shell.ErrorLog.Write("The walkthrough couldn't create its log", e);
        }
    }

    /// Number of FAIL lines so far.
    public int Failures { get; private set; }

    /// Whether the DONE line has been written (nothing more is logged after it).
    public bool IsDone
    {
        get
        {
            lock (_gate) return _done;
        }
    }

    public void Step(string text) => Write($"STEP {text}");

    public void Check(string name, bool passed, Func<string>? detail = null)
    {
        if (passed) Write($"PASS {name}");
        else Fail(name, Safe(detail));
    }

    public void Fail(string name, string detail) => Write($"FAIL {name} — {OneLine(detail)}", failure: true);

    public void Fail(string name, Exception error) => Fail(name, Describe(error));

    /// Writes the last line. False if it was already written.
    public bool Done(int elements)
    {
        lock (_gate)
        {
            if (_done) return false;
            WriteLine($"DONE elements={elements} failures={Failures}");
            _done = true;
            _writer?.Dispose();
            return true;
        }
    }

    void Write(string line, bool failure = false)
    {
        lock (_gate)
        {
            if (_done) return;
            if (failure) Failures++;
            WriteLine(line);
        }
    }

    void WriteLine(string line)
    {
        System.Diagnostics.Trace.WriteLine($"[walkthrough] {line}");
        try
        {
            _writer?.WriteLine(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The disk is gone; the trace output above still has the line.
        }
    }

    static string Safe(Func<string>? detail)
    {
        if (detail is null) return "";
        try
        {
            return detail();
        }
        catch (Exception e)
        {
            return $"(detail unavailable: {e.Message})";
        }
    }

    /// "InvalidOperationException: message at Wheelhouse.Something.Method(…)".
    public static string Describe(Exception error)
    {
        var inner = error is AggregateException { InnerExceptions.Count: 1 } aggregate ? aggregate.InnerExceptions[0] : error;
        var where = inner.StackTrace?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return where is null ? $"{inner.GetType().Name}: {inner.Message}" : $"{inner.GetType().Name}: {inner.Message} {where}";
    }

    static string OneLine(string text) =>
        string.Join(" | ", text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
