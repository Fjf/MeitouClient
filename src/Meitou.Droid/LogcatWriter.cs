using System.Text;
using Android.Util;

namespace Meitou.Droid;

/// <summary>
/// Console output as logcat: each written line goes to <see cref="Log"/> under one tag, split into pieces the log's per-line cap can carry (the
/// ring buffer drops the tail of a long line). Installed over <see cref="Console.Out"/> and <see cref="Console.Error"/> before the engine starts,
/// so logcat is the terminal the engine writes into; the engine's own log.txt tee in logcat's process keeps working over it.
/// </summary>
sealed class LogcatWriter(string tag) : TextWriter
{
    /// <summary>
    /// Characters per logcat piece (the buffer's line cap is ~4 KB of bytes; one-liners and multi-line dumps both ride this).
    /// </summary>
    const int PieceChars = 1000;

    /// <summary>
    /// The line being accumulated until its newline arrives.
    /// </summary>
    readonly StringBuilder _line = new();

    /// <inheritdoc/>
    public override Encoding Encoding => Encoding.UTF8;

    /// <inheritdoc/>
    public override void Write(char value)
    {
        if (value == '\n')
        {
            FlushLine();
            return;
        }
        if (value != '\r') _line.Append(value);
    }

    /// <inheritdoc/>
    public override void WriteLine() => FlushLine();

    /// <inheritdoc/>
    public override void WriteLine(string? value)
    {
        if (value is not null) _line.Append(value);
        FlushLine();
    }

    /// <summary>
    /// Writes the accumulated line (however many pieces it takes) and starts a new one.
    /// </summary>
    void FlushLine()
    {
        string text = _line.ToString();
        _line.Clear();
        for (int at = 0; at < Math.Max(text.Length, 1); at += PieceChars)
            Log.WriteLine(LogPriority.Info, tag, text.Substring(at, Math.Min(PieceChars, text.Length - at)));
    }
}
