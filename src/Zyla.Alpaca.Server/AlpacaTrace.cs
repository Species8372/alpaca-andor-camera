using System.Diagnostics;

namespace Zyla.Alpaca.Server;

internal static class AlpacaTrace
{
    private static readonly string? PathName = Environment.GetEnvironmentVariable("ZYLA_ALPACA_TRACE");
    private static readonly Lock Gate = new();
    private static readonly StreamWriter? Writer = Open();

    internal static bool Enabled => Writer != null;

    internal static void Write(string message)
    {
        if (Writer == null) return;
        lock (Gate)
        {
            Writer.Write(Stopwatch.GetTimestamp());
            Writer.Write('\t');
            Writer.Write(DateTime.UtcNow.ToString("O"));
            Writer.Write('\t');
            Writer.WriteLine(message);
        }
    }

    private static StreamWriter? Open()
    {
        if (string.IsNullOrWhiteSpace(PathName)) return null;
        var writer = new StreamWriter(new FileStream(PathName, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true
        };
        return writer;
    }
}
