using System.Globalization;
using Capture.Core;

namespace Capture.App.Platform;

/// <summary>Writes <c>capture-yyyyMMdd.log</c> in local time, and keeps 7 days of files.</summary>
public sealed class FileLogSink : ILogSink
{
    const string Prefix = "capture-";
    static readonly TimeSpan Keep = TimeSpan.FromDays(7);

    readonly string folder;
    readonly TimeProvider time;
    readonly Lock gate = new();

    public FileLogSink(string folder, TimeProvider time)
    {
        this.folder = folder;
        this.time = time;
        Directory.CreateDirectory(folder);
        DeleteOld();
    }

    public void Write(LogLevel level, string line)
    {
        var now = time.GetLocalNow();
        var file = Path.Combine(folder, $"{Prefix}{now:yyyyMMdd}.log");
        var text = $"{now:HH:mm:ss.fff} {level.ToString().ToUpperInvariant()} {line}{Environment.NewLine}";
        lock (gate) File.AppendAllText(file, text);
    }

    void DeleteOld()
    {
        var today = time.GetLocalNow().Date;
        foreach (var path in Directory.EnumerateFiles(folder, Prefix + "*.log"))
        {
            var stamp = Path.GetFileNameWithoutExtension(path)[Prefix.Length..];
            if (DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && today - day > Keep)
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }
}
