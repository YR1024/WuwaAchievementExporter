using System.IO;
using System.Text;

namespace WuwaAchievementGui;

internal sealed class UiLogWriter : TextWriter
{
    private readonly Action<string> onLine;
    private readonly TextWriter fileWriter;
    private readonly StringBuilder buffer = new();
    private readonly object syncRoot = new();

    public UiLogWriter(Action<string> onLine, TextWriter fileWriter)
    {
        this.onLine = onLine;
        this.fileWriter = fileWriter;
    }

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (syncRoot)
        {
            if (value == '\n')
            {
                FlushLine();
            }
            else if (value != '\r')
            {
                buffer.Append(value);
            }
        }
    }

    public override void WriteLine(string? value)
    {
        lock (syncRoot)
        {
            if (value is not null) buffer.Append(value);
            FlushLine();
        }
    }

    public override void Flush()
    {
        lock (syncRoot)
        {
            if (buffer.Length > 0) FlushLine();
            fileWriter.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
            fileWriter.Dispose();
        }
        base.Dispose(disposing);
    }

    private void FlushLine()
    {
        string line = buffer.ToString();
        buffer.Clear();
        onLine(line);
        fileWriter.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}");
        fileWriter.Flush();
    }
}
