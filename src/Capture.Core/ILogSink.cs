namespace Capture.Core;

/// <summary>Where log lines go. The app writes a daily file; the default drops everything.</summary>
public interface ILogSink
{
    void Write(LogLevel level, string line);
}
