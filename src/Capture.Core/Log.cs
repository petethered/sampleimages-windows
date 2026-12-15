using System.Globalization;
using System.Text;

namespace Capture.Core;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>Where log lines go. The app writes a daily file; the default drops everything.</summary>
public interface ILogSink
{
    void Write(LogLevel level, string line);
}

/// <summary>A value that is safe to log as is: wrap it with <see cref="Log.Public"/>.</summary>
public readonly record struct PublicValue(object? Value);

/// <summary>
/// The app's only logger. <c>{Name}</c> holes are filled in order. Every value is written as
/// <c>&lt;private&gt;</c> unless it can't carry user text (numbers, bools, enums, types) or is
/// wrapped in <see cref="Public"/>. Exceptions are written as their type name only, since their
/// messages can hold addresses. Never pass a token, OCR text, a window title or an address
/// through <see cref="Public"/>.
/// </summary>
public static class Log
{
    const string Private = "<private>";

    public static ILogSink Sink { get; set; } = new NullSink();

    public static PublicValue Public(object? value) => new(value);

    public static void Debug(string template, params object?[] args) => Write(LogLevel.Debug, template, args);
    public static void Info(string template, params object?[] args) => Write(LogLevel.Info, template, args);
    public static void Warn(string template, params object?[] args) => Write(LogLevel.Warn, template, args);
    public static void Error(string template, params object?[] args) => Write(LogLevel.Error, template, args);

    static void Write(LogLevel level, string template, object?[] args)
    {
        try { Sink.Write(level, Render(template, args)); }
        catch { /* logging must never take the app down */ }
    }

    internal static string Render(string template, object?[] args)
    {
        var sb = new StringBuilder(template.Length + 16);
        var next = 0;
        for (var i = 0; i < template.Length; i++)
        {
            var close = template[i] == '{' ? template.IndexOf('}', i + 1) : -1;
            if (close < 0 || next >= args.Length) { sb.Append(template[i]); continue; }
            sb.Append(Show(args[next++]));
            i = close;
        }
        return sb.ToString();
    }

    static string Show(object? value) => value switch
    {
        null => "null",
        PublicValue p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? "null",
        Exception e => Describe(e),
        Type t => t.Name,
        bool or Enum => value.ToString()!,
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or TimeSpan
            => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        _ => Private,
    };

    /// <summary>The type, and the method that threw it (method names hold no user data; messages can).</summary>
    static string Describe(Exception e)
    {
        var innermost = e;
        while (innermost.InnerException is { } inner) innermost = inner;
        return innermost == e ? Where(e) : $"{e.GetType().Name} ← {Where(innermost)}";
    }

    static string Where(Exception e)
    {
        var method = new System.Diagnostics.StackTrace(e, fNeedFileInfo: false).GetFrame(0)?.GetMethod();
        return method?.DeclaringType is { } type ? $"{e.GetType().Name} at {type.Name}.{method.Name}" : e.GetType().Name;
    }

    sealed class NullSink : ILogSink
    {
        public void Write(LogLevel level, string line) { }
    }
}
